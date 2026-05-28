using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

enum TileType
{
    Air = 0,
    Dirt = 1,
    Stone = 2,
    Wood = 3,
    Sand = 4,
    Lava = 5,
    CraftingTable = 6,
    Grass = 7,
    Plank = 8,
}

enum ItemType
{
    Dirt = 1,
    Stone = 2,
    Wood = 3,
    Sand = 4,
    Lava = 5,
    CraftingTable = 6,
    Grass = 7,
    Plank = 8,
    Stick = 9,
    WoodPickaxe = 10,
    StonePickaxe = 11,
}
struct Tile
{
    public TileType type;
    public byte metadata;
}

struct InventorySlot
{
    public ItemType item;
    public int count;
    public int durability;
}

struct Recipe
{
    public ItemType[] inputs;
    public ItemType output;
    public int outputCount;
}

class Player
{
    public int Id;
    public TcpClient Client;
    public NetworkStream Stream;
    public int X, Y, Z;
    public bool Disconnected;
    public HashSet<(int, int)> LoadedChunks = new();
    public InventorySlot[] Inventory = new InventorySlot[10];
}

class Program
{
    const int W     = 2048;
    const int H     = 2048;
    const int ZL    = 8;
    const int CHUNK = 16;
    const int TOOL_DURABILITY = 100;
    const int INV_MAX = 64;

    static Tile[,,] world = new Tile[W, H, ZL];

    static List<Player> players = new();
    static int nextId = 0;
    static object lockObj = new();

    static readonly Recipe[] BootstrapRecipes = new[]
    {
        new Recipe { inputs = new[] { ItemType.Wood, ItemType.Wood, ItemType.Wood, ItemType.Wood }, output = ItemType.CraftingTable, outputCount = 1 },
    };

    static readonly Recipe[] FullRecipes = new[]
    {
        new Recipe { inputs = new[] { ItemType.Wood, ItemType.Wood, ItemType.Wood, ItemType.Wood }, output = ItemType.Plank, outputCount = 4 },
        new Recipe { inputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Plank, ItemType.Plank }, output = ItemType.Stick, outputCount = 4 },
        new Recipe { inputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Plank, ItemType.Stick, ItemType.Stick }, output = ItemType.WoodPickaxe, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Stone, ItemType.Stone, ItemType.Stone, ItemType.Stick, ItemType.Stick }, output = ItemType.StonePickaxe, outputCount = 1 },
    };

    static void Main()
    {
        Console.WriteLine("Generating world...");
        GenerateWorld();
        Console.WriteLine("World ready.");

        var server = new TcpListener(IPAddress.Any, 7777);
        server.Start();
        Console.WriteLine("Server running on 0.0.0.0:7777");

        while (true)
        {
            Accept(server);
            ReadInputs();
            StreamChunks();
            ApplyGravity();
            BroadcastPlayers();
            Thread.Sleep(50);
        }
    }

    static void GenerateWorld()
    {
        var r = new Random(1);

        for (int x = 0; x < W; x++)
        for (int y = 0; y < H; y++)
        {
            world[x, y, 0].type = TileType.Stone;
            world[x, y, 1].type = TileType.Stone;
            world[x, y, 2].type = TileType.Stone;
            world[x, y, 3].type = TileType.Stone;
            
            double rand = r.NextDouble();
            if (rand < 0.1) world[x, y, 4].type = TileType.Wood;
            else if (rand < 0.15) world[x, y, 4].type = TileType.Dirt;
            else world[x, y, 4].type = TileType.Grass;

            world[x, y, 5].type = TileType.Air;
            world[x, y, 6].type = TileType.Air;
            world[x, y, 7].type = TileType.Air;
        }

        int riverCount = 6;
        for (int ri = 0; ri < riverCount; ri++)
        {
            int edge = r.Next(4);
            int rx, ry;
            double heading;

            switch (edge)
            {
                case 0: rx = r.Next(W); ry = 0;     heading = Math.PI / 2;  break;
                case 1: rx = r.Next(W); ry = H - 1; heading = -Math.PI / 2; break;
                case 2: rx = 0;     ry = r.Next(H); heading = 0;            break;
                default:rx = W - 1; ry = r.Next(H); heading = Math.PI;      break;
            }

            int maxSteps = W + H;
            for (int step = 0; step < maxSteps; step++)
            {
                for (int ox = -1; ox <= 1; ox++)
                for (int oy = -1; oy <= 1; oy++)
                {
                    if (ox != 0 && oy != 0) continue;
                    int tx = rx + ox, ty = ry + oy;
                    if (tx >= 0 && ty >= 0 && tx < W && ty < H)
                        world[tx, ty, 4].type = TileType.Air;
                }

                for (int ox = -2; ox <= 2; ox++)
                for (int oy = -2; oy <= 2; oy++)
                {
                    if (Math.Abs(ox) != 2 && Math.Abs(oy) != 2) continue;
                    if (ox != 0 && oy != 0) continue;
                    int tx = rx + ox, ty = ry + oy;
                    if (tx >= 0 && ty >= 0 && tx < W && ty < H && world[tx, ty, 4].type != TileType.Air)
                        world[tx, ty, 4].type = TileType.Sand;
                }

                rx += (int)Math.Round(Math.Cos(heading));
                ry += (int)Math.Round(Math.Sin(heading));
                if (rx < 0 || ry < 0 || rx >= W || ry >= H) break;
                heading += (r.NextDouble() - 0.5) * 0.35;
            }
        }
    }

    static void Accept(TcpListener server)
    {
        if (!server.Pending()) return;

        var c = server.AcceptTcpClient();
        c.NoDelay = true;

        var p = new Player
        {
            Id     = nextId++,
            Client = c,
            Stream = c.GetStream(),
            X      = 500,
            Y      = 500,
            Z      = 4
        };

        p.Inventory[0] = new InventorySlot { item = ItemType.Wood, count = 8, durability = -1 };
        p.Inventory[1] = new InventorySlot { item = ItemType.Stone, count = 4, durability = -1 };

        lock (lockObj) players.Add(p);

        Send(p.Stream, $"WELCOME|{p.Id}\n");
        SendWorld(p);
        Console.WriteLine($"Client {p.Id} connected at ({p.X},{p.Y},{p.Z})");
    }

    static void SendWorld(Player p)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WORLD_BEGIN");

        int cx = p.X / CHUNK;
        int cy = p.Y / CHUNK;

        for (int dx = -2; dx <= 2; dx++)
        for (int dy = -2; dy <= 2; dy++)
            AppendChunk(sb, cx + dx, cy + dy, ref p.LoadedChunks);

        sb.AppendLine("WORLD_END");
        Send(p.Stream, sb.ToString());
    }

    static void AppendChunk(StringBuilder sb, int cx, int cy, ref HashSet<(int,int)> loaded)
    {
        loaded.Add((cx, cy));
        sb.AppendLine($"CHUNK|{cx}|{cy}");

        int ox = cx * CHUNK;
        int oy = cy * CHUNK;

        for (int z = 0; z < ZL; z++)
        {
            for (int lx = 0; lx < CHUNK; lx++)
            for (int ly = 0; ly < CHUNK; ly++)
            {
                int wx = ox + lx;
                int wy = oy + ly;
                if (wx < 0 || wy < 0 || wx >= W || wy >= H) continue;
                Tile tile = world[wx, wy, z];
                if (tile.type != TileType.Air)
                    sb.AppendLine($"TILE|{wx}|{wy}|{z}|{(int)tile.type}");
            }
        }

        sb.AppendLine("END_CHUNK");
    }

    static Dictionary<int, string> readBuffers = new();

    static void ReadInputs()
    {
        for (int i = players.Count - 1; i >= 0; i--)
        {
            var p = players[i];
            try
            {
                if (!p.Stream.DataAvailable) continue;

                byte[] buf = new byte[4096];
                int len = p.Stream.Read(buf, 0, buf.Length);
                if (len == 0) { RemovePlayer(p); continue; }

                if (!readBuffers.TryGetValue(p.Id, out string leftover))
                    leftover = "";

                leftover += Encoding.UTF8.GetString(buf, 0, len);

                int nl;
                while ((nl = leftover.IndexOf('\n')) >= 0)
                {
                    string line = leftover[..nl];
                    leftover    = leftover[(nl + 1)..];

                    if (line.StartsWith("INPUT|"))         HandleMove(p, line);
                    else if (line.StartsWith("MINE|"))      HandleMine(p, line);
                    else if (line.StartsWith("PLACE|"))     HandlePlace(p, line);
                    else if (line.StartsWith("MOVE_Z|"))    HandleMoveZ(p, line);
                    else if (line.StartsWith("CRAFT|"))     HandleCraft(p, line);
                    else if (line.StartsWith("CRAFT_BOOTSTRAP|")) HandleCraftBootstrap(p, line);
                }

                readBuffers[p.Id] = leftover;
            }
            catch { RemovePlayer(p); }
        }
    }

    static void HandleMove(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 3) return;
        if (!int.TryParse(parts[1], out int dx)) return;
        if (!int.TryParse(parts[2], out int dy)) return;

        int nx = Math.Clamp(p.X + dx, 0, W - 1);
        int ny = Math.Clamp(p.Y + dy, 0, H - 1);

        Tile t = world[nx, ny, p.Z];
        if (IsSolid(t.type)) return;

        p.X = nx;
        p.Y = ny;
    }

    static bool IsSolid(TileType type) => type == TileType.Stone || type == TileType.Wood || type == TileType.Lava || type == TileType.CraftingTable;

    static void HandleMine(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 5) return;
        if (!int.TryParse(parts[1], out int x)) return;
        if (!int.TryParse(parts[2], out int y)) return;
        if (!int.TryParse(parts[3], out int z)) return;
        if (!int.TryParse(parts[4], out int slot)) return;
        if (!InBounds(x, y, z)) return;

        int dx = Math.Abs(x - p.X);
        int dy = Math.Abs(y - p.Y);
        if (dx + dy != 1) return;

        if (!(z == p.Z || z == p.Z - 1)) return;

        Tile current = world[x, y, z];
        if (current.type == TileType.Air)
            return;

        ItemType equippedTool = p.Inventory[slot].count > 0 ? p.Inventory[slot].item : ItemType.Dirt;
        if (!CanMineTile(current.type, equippedTool))
            return;
        if ((!IsSolid(world[x,y,z].type))) {world[x, y, z].type = TileType.Air;}
        else world[x, y, z].type = TileType.Dirt;
        BroadcastTile(x, y, z, (int)TileType.Air);

        ItemType mined = TileToItem(current.type);
        GiveItem(p, mined, 1, -1);

        // Send updated inventory for all slots
        for (int i = 0; i < 10; i++)
        {
            Send(p.Stream, $"GIVE|{(int)p.Inventory[i].item}|{p.Inventory[i].count}|{p.Inventory[i].durability}\n");
        }

        Console.WriteLine($"Player {p.Id} mined {current.type} at ({x},{y},{z})");
    }

    static int selectedSlot(Player p)
    {
        for (int i = 0; i < 10; i++)
            if (p.Inventory[i].count > 0) return i;
        return 0;
    }

    static bool CanMineTile(TileType tile, ItemType equippedTool) => tile switch
    {
        TileType.Wood or TileType.Dirt or TileType.Sand or TileType.Grass or TileType.Plank or TileType.CraftingTable => true,
        TileType.Stone => equippedTool == ItemType.WoodPickaxe || equippedTool == ItemType.StonePickaxe,
        TileType.Lava => equippedTool == ItemType.StonePickaxe,
        _ => false
    };

    static ItemType TileToItem(TileType tile) => (ItemType)(int)tile;

    static void HandlePlace(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 5) { Console.WriteLine("Place: wrong length"); return; }
        if (!int.TryParse(parts[1], out int x)) { Console.WriteLine("Place: parse x failed"); return; }
        if (!int.TryParse(parts[2], out int y)) { Console.WriteLine("Place: parse y failed"); return; }
        if (!int.TryParse(parts[3], out int z)) { Console.WriteLine("Place: parse z failed"); return; }
        if (!int.TryParse(parts[4], out int tileInt)) { Console.WriteLine("Place: parse tile failed"); return; }

        TileType tileType = (TileType)tileInt;
        if (!InBounds(x, y, z)) { Console.WriteLine($"Place: out of bounds {x},{y},{z}"); return; }

        Tile current = world[x, y, z];
        Console.WriteLine($"Place attempt at ({x},{y},{z}), current tile: {current.type}");
        if (IsSolid(current.type)) { Console.WriteLine("Place: target is solid"); return; }

        foreach (var other in players)
            if (other.X == x && other.Y == y && other.Z == z) { Console.WriteLine("Place: player in way"); return; }

        world[x, y, z].type = tileType;
        BroadcastTile(x, y, z, tileInt);

        Console.WriteLine($"Player {p.Id} placed {tileType} at ({x},{y},{z})");
    }

    static void HandleMoveZ(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 2) return;
        if (!int.TryParse(parts[1], out int dz)) return;

        int nz = p.Z + dz;
        if (nz < 0 || nz >= ZL) return;

        if (dz > 0)
        {
            Tile dest = world[p.X, p.Y, nz];
            if (IsSolid(dest.type)){Console.WriteLine("MoveZ: target is solid"); return;}  // Can only climb into solid blocks
        }
        else if (dz < 0)
        {
            Tile dest = world[p.X, p.Y, nz];
            if (IsSolid(dest.type)){Console.WriteLine("MoveZ: target is solid"); return;}  // Can only climb into solid blocks
        }

        p.Z = nz;
        Console.WriteLine($"Player {p.Id} moved to Z={nz}");
    }

    static void HandleCraft(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 5) return;
        if (!int.TryParse(parts[1], out int recipeIdx)) return;
        if (!int.TryParse(parts[2], out int tx)) return;
        if (!int.TryParse(parts[3], out int ty)) return;
        if (!int.TryParse(parts[4], out int tz)) return;

        if (recipeIdx < 0 || recipeIdx >= FullRecipes.Length) return;

        var recipe = FullRecipes[recipeIdx];

        if (!InBounds(tx, ty, tz) || world[tx, ty, tz].type != TileType.CraftingTable)
        {
            SendError(p, "you cant do that");
            return;
        }

        if (!TryConsumeCraft(p, recipe))
        {
            SendError(p, "missing ingredients");
            return;
        }

        // Send updated inventory for all slots
        for (int i = 0; i < 10; i++)
        {
            Send(p.Stream, $"GIVE|{(int)p.Inventory[i].item}|{p.Inventory[i].count}|{p.Inventory[i].durability}\n");
        }

        GiveItem(p, recipe.output, recipe.outputCount, recipe.output == ItemType.WoodPickaxe || recipe.output == ItemType.StonePickaxe ? TOOL_DURABILITY : -1);
        Console.WriteLine($"Player {p.Id} crafted {recipe.output}");
    }

    static void HandleCraftBootstrap(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 2) return;
        if (!int.TryParse(parts[1], out int recipeIdx)) return;

        if (recipeIdx < 0 || recipeIdx >= BootstrapRecipes.Length) return;

        var recipe = BootstrapRecipes[recipeIdx];

        if (!TryConsumeCraft(p, recipe))
        {
            SendError(p, "missing ingredients");
            return;
        }

        // Send updated inventory for all slots
        for (int i = 0; i < 10; i++)
        {
            Send(p.Stream, $"GIVE|{(int)p.Inventory[i].item}|{p.Inventory[i].count}|{p.Inventory[i].durability}\n");
        }

        GiveItem(p, recipe.output, recipe.outputCount, recipe.output == ItemType.WoodPickaxe || recipe.output == ItemType.StonePickaxe ? TOOL_DURABILITY : -1);
        Console.WriteLine($"Player {p.Id} bootstrap crafted {recipe.output}");
    }
    static bool TryConsumeCraft(Player p, Recipe recipe)
    {
        var needed = new Dictionary<ItemType, int>();
        foreach (var inp in recipe.inputs)
            needed[inp] = needed.ContainsKey(inp) ? needed[inp] + 1 : 1;

        var available = new Dictionary<ItemType, int>();
        for (int i = 0; i < 10; i++)
        {
            if (p.Inventory[i].count > 0)
                available[p.Inventory[i].item] = available.ContainsKey(p.Inventory[i].item)
                    ? available[p.Inventory[i].item] + p.Inventory[i].count
                    : p.Inventory[i].count;
        }

        foreach (var (item, count) in needed)
        {
            if (!available.ContainsKey(item) || available[item] < count)
                return false;
        }

        foreach (var (item, count) in needed)
        {
            int toRemove = count;
            for (int i = 0; i < 10 && toRemove > 0; i++)
            {
                if (p.Inventory[i].item == item && p.Inventory[i].count > 0)
                {
                    int removed = Math.Min(toRemove, p.Inventory[i].count);
                    p.Inventory[i].count -= removed;
                    toRemove -= removed;
                }
            }
        }

        return true;
    }

    static void SendError(Player p, string reason)
    {
        Send(p.Stream, $"CRAFT_FAIL|{reason}\n");
    }

    static void GiveItem(Player p, ItemType item, int count, int durability)
    {
        int slot = -1;
        for (int i = 0; i < 10; i++)
        {
            if (p.Inventory[i].item == item && p.Inventory[i].count > 0)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
            for (int i = 0; i < 10; i++)
                if (p.Inventory[i].count == 0) { slot = i; break; }

        if (slot >= 0)
        {
            p.Inventory[slot].item = item;
            p.Inventory[slot].count = Math.Min(INV_MAX, p.Inventory[slot].count + count);
            p.Inventory[slot].durability = durability;

            Send(p.Stream, $"GIVE|{(int)item}|{p.Inventory[slot].count}|{durability}\n");
        }
    }

    static void BroadcastTile(int x, int y, int z, int tileInt)
    {
        byte[] data = Encoding.UTF8.GetBytes($"TILE|{x}|{y}|{z}|{tileInt}\n");
        for (int i = players.Count - 1; i >= 0; i--)
        {
            try   { players[i].Stream.Write(data, 0, data.Length); }
            catch { RemovePlayer(players[i]); }
        }
    }

    static void ApplyGravity()
    {
        lock (lockObj)
        {
            foreach (var p in players)
            {
                // Fall while there is empty space below the player
                while (p.Z > 0 && InBounds(p.X, p.Y, p.Z - 1) && world[p.X, p.Y, p.Z - 1].type == TileType.Air && world[p.X, p.Y, p.Z].type == TileType.Air)
                {
                    p.Z--;
                    Console.WriteLine($"Player {p.Id} fell to Z={p.Z}");
                }
            }
        }
    }

    static void StreamChunks()
    {
        lock (lockObj)
        {
            foreach (var p in players)
            {
                int pcx = p.X / CHUNK;
                int pcy = p.Y / CHUNK;

                for (int dx = -2; dx <= 2; dx++)
                for (int dy = -2; dy <= 2; dy++)
                {
                    var key = (pcx + dx, pcy + dy);
                    if (p.LoadedChunks.Contains(key)) continue;

                    p.LoadedChunks.Add(key);
                    var sb = new StringBuilder();
                    AppendChunkNoTrack(sb, key.Item1, key.Item2);
                    try { Send(p.Stream, sb.ToString()); } catch { }
                }
            }
        }
    }

    static void AppendChunkNoTrack(StringBuilder sb, int cx, int cy)
    {
        sb.AppendLine($"CHUNK|{cx}|{cy}");
        int ox = cx * CHUNK, oy = cy * CHUNK;

        for (int z = 0; z < ZL; z++)
        {
            for (int lx = 0; lx < CHUNK; lx++)
            for (int ly = 0; ly < CHUNK; ly++)
            {
                int wx = ox + lx, wy = oy + ly;
                if (wx < 0 || wy < 0 || wx >= W || wy >= H) continue;
                Tile tile = world[wx, wy, z];
                if (tile.type != TileType.Air)
                    sb.AppendLine($"TILE|{wx}|{wy}|{z}|{(int)tile.type}");
            }
        }

        sb.AppendLine("END_CHUNK");
    }

    static void BroadcastPlayers()
    {
        var sb = new StringBuilder();
        foreach (var p in players)
            sb.AppendLine($"PLAYER|{p.Id}|{p.X}|{p.Y}|{p.Z}");

        byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
        for (int i = players.Count - 1; i >= 0; i--)
        {
            try   { players[i].Stream.Write(data, 0, data.Length); }
            catch { RemovePlayer(players[i]); }
        }
    }

    static void RemovePlayer(Player p)
    {
        if (p.Disconnected) return;
        p.Disconnected = true;

        try { p.Stream?.Close(); } catch { }
        try { p.Client?.Close(); } catch { }

        players.Remove(p);
        readBuffers.Remove(p.Id);
        Console.WriteLine($"Client {p.Id} disconnected");

        byte[] data = Encoding.UTF8.GetBytes($"DISCONNECT|{p.Id}\n");
        foreach (var other in players)
            try { other.Stream.Write(data, 0, data.Length); } catch { }
    }

    static bool InBounds(int x, int y, int z) =>
        x >= 0 && y >= 0 && z >= 0 && x < W && y < H && z < ZL;

    static void Send(NetworkStream s, string msg)
    {
        byte[] data = Encoding.UTF8.GetBytes(msg);
        s.Write(data, 0, data.Length);
    }
}