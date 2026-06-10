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
    Water = 9,
    Copper = 13,
    Iron = 14,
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
    Stick = 10,
    WoodPickaxe = 11,
    StonePickaxe = 12,
    Copper = 13,
    Iron = 14,
    CopperPickaxe = 15,
    WoodAxe = 16,
    StoneAxe = 17,
    CopperAxe = 18,
    WoodShovel = 19,
    StoneShovel = 20,
    CopperShovel = 21,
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
    public HashSet<(int, int, int)> LoadedChunks = new();
    public InventorySlot[] Inventory = new InventorySlot[10];
}

class Program
{
    const int W       = 2048;
    const int H       = 2048;
    const int ZL      = 64;
    const int SURFACE_Z = 32;
    const int CHUNK   = 16;
    const int CHUNK_Z = 8;
    const int INV_MAX = 64;

    static int GetToolDurability(ItemType item) => item switch
    {
        ItemType.WoodPickaxe => 80,
        ItemType.StonePickaxe => 170,
        ItemType.CopperPickaxe => 400,
        ItemType.WoodAxe => 80,
        ItemType.StoneAxe => 170,
        ItemType.CopperAxe => 400,
        ItemType.WoodShovel => 80,
        ItemType.StoneShovel => 170,
        ItemType.CopperShovel => 400,
        _ => -1,
    };

    static Tile[,,] world = new Tile[W, H, ZL];

    static List<Player> players = new();
    static int nextId = 0;
    static object lockObj = new();
    static HashSet<(int, int, int)> generatedChunks = new();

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
        new Recipe { inputs = new[] { ItemType.Copper, ItemType.Copper, ItemType.Copper, ItemType.Stick, ItemType.Stick }, output = ItemType.CopperPickaxe, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Stick, ItemType.Stick }, output = ItemType.WoodAxe, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Stone, ItemType.Stone, ItemType.Stick, ItemType.Stick }, output = ItemType.StoneAxe, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Copper, ItemType.Copper, ItemType.Stick, ItemType.Stick }, output = ItemType.CopperAxe, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Stick }, output = ItemType.WoodShovel, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Stone, ItemType.Stone, ItemType.Stick }, output = ItemType.StoneShovel, outputCount = 1 },
        new Recipe { inputs = new[] { ItemType.Copper, ItemType.Copper, ItemType.Stick }, output = ItemType.CopperShovel, outputCount = 1 },
    };


    static void Main()
    {
        Console.WriteLine("Initializing world...");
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
        // Initialize rivers on startup
        var riverRandom = new Random(1);
        int riverCount = 120;
        for (int ri = 0; ri < riverCount; ri++)
        {
            int edge = riverRandom.Next(4);
            int rx, ry;
            double heading;

            switch (edge)
            {
                case 0: rx = riverRandom.Next(W); ry = 0;     heading = Math.PI / 2;  break;
                case 1: rx = riverRandom.Next(W); ry = H - 1; heading = -Math.PI / 2; break;
                case 2: rx = 0;     ry = riverRandom.Next(H); heading = 0;            break;
                default:rx = W - 1; ry = riverRandom.Next(H); heading = Math.PI;      break;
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
                        world[tx, ty, SURFACE_Z].type = TileType.Sand;
                }

                for (int ox = -2; ox <= 2; ox++)
                for (int oy = -2; oy <= 2; oy++)
                {
                    if (Math.Abs(ox) != 2 && Math.Abs(oy) != 2) continue;
                    if (ox != 0 && oy != 0) continue;
                    int tx = rx + ox, ty = ry + oy;
                    if (tx >= 0 && ty >= 0 && tx < W && ty < H && world[tx, ty, SURFACE_Z].type != TileType.Air)
                        world[tx, ty, SURFACE_Z].type = TileType.Water;
                }

                rx += (int)Math.Round(Math.Cos(heading));
                ry += (int)Math.Round(Math.Sin(heading));
                if (rx < 0 || ry < 0 || rx >= W || ry >= H) break;
                heading += (riverRandom.NextDouble() - 0.5) * 0.35;
            }
        }
    }

    static void GenerateColumn(int x, int y)
    {
        if (x < 0 || y < 0 || x >= W || y >= H) return;

        // Per-(x,y) deterministic random so world is reproducible
        int seed = unchecked((x * 1283790) ^ (y * 162347) ^ 1);
        var r = new Random(seed);

        // stone/ore layers up to the surface
        for (int z = 0; z < SURFACE_Z; z++)
        {
            double random = r.NextDouble();
            if (z < 20)
            {
                if (random < 0.0025) world[x, y, z].type = TileType.Iron;
                else if (random < 0.0075) world[x, y, z].type = TileType.Copper;
                else world[x, y, z].type = TileType.Stone;
            }
            else if (z < 30)
            {
                if (random < 0.0005) {world[x, y, z].type = TileType.Copper;}
                else world[x, y, z].type = TileType.Stone;
            }
            else
            {
                world[x, y, z].type = TileType.Stone;
            }
            if (random < 0.015 && (world[x-1,y,z].type == TileType.Copper || world[x+1,y,z].type == TileType.Copper || world[x,y-1,z].type == TileType.Copper || world[x,y+1,z].type == TileType.Copper))
                world[x, y, z].type = TileType.Copper;
        }

        // surface
        double rand = r.NextDouble();
        if (world[x,y,SURFACE_Z].type == TileType.Water || world[x,y,SURFACE_Z].type == TileType.Sand) return;
        if (rand < 0.02) world[x, y, SURFACE_Z].type = TileType.Wood;
        else if (rand < 0.05) world[x, y, SURFACE_Z].type = TileType.Dirt;
        else world[x, y, SURFACE_Z].type = TileType.Grass;
        // above surface
        for (int z = SURFACE_Z + 1; z < ZL; z++)
            world[x, y, z].type = TileType.Air;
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
            Z      = SURFACE_Z
        };

        lock (lockObj) players.Add(p);

        Send(p.Stream, $"WELCOME|{p.Id}\n");
        SendWorld(p);
        Console.WriteLine($"Client {p.Id} connected at ({p.X},{p.Y},{p.Z})");
    }

    static void SendWorld(Player p)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WORLD_BEGIN");
        sb.AppendLine("WORLD_END");
        Send(p.Stream, sb.ToString());
    }

    static void EnsureChunkGenerated(int cx, int cy, int cz)
    {
        var key = (cx, cy, cz);
        lock (lockObj)
        {
            if (generatedChunks.Contains(key)) return;
            generatedChunks.Add(key);

            int ox = cx * CHUNK;
            int oy = cy * CHUNK;

            for (int lx = 0; lx < CHUNK; lx++)
            for (int ly = 0; ly < CHUNK; ly++)
            {
                int wx = ox + lx;
                int wy = oy + ly;
                GenerateColumn(wx, wy);
            }
        }
    }

    static Dictionary<int, string?> readBuffers = new();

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

                if (!readBuffers.TryGetValue(p.Id, out string? leftover) || leftover == null)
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

    static bool IsSolid(TileType type) => type == TileType.Stone || 
        type == TileType.Wood || 
        type == TileType.Lava || 
        type == TileType.CraftingTable ||
        type == TileType.Copper ||
        type == TileType.Iron;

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

        if (Math.Abs(z - p.Z) > 1) return;

        EnsureChunkGenerated(x / CHUNK, y / CHUNK, z / CHUNK_Z);

        Tile current = world[x, y, z];
        if (current.type == TileType.Air)
            return;

        ItemType equippedTool = p.Inventory[slot].count > 0 ? p.Inventory[slot].item : ItemType.Dirt;
        if (!CanMineTile(current.type, equippedTool))
            return;

        // Remove the block
        if (!IsSolid(world[x,y,z].type)) 
        {
            world[x, y, z].type = TileType.Air;
            BroadcastTile(x, y, z, (int)TileType.Air);
        }
        else 
        {
            world[x, y, z].type = TileType.Dirt;
            BroadcastTile(x, y, z, (int)TileType.Dirt);
        }

        ItemType mined = TileToItem(current.type);
        GiveItem(p, mined, 1, -1);

        // Handle tool durability (server-controlled per-tool values)
        if (slot >= 0 && p.Inventory[slot].count > 0)
        {
            int toolDur = GetToolDurability(p.Inventory[slot].item);
            if (toolDur > 0)
            {
                p.Inventory[slot].durability--;
                if (p.Inventory[slot].durability <= 0)
                {
                    p.Inventory[slot].count = 0;
                    p.Inventory[slot].durability = -1;
                    Console.WriteLine($"Player {p.Id}'s tool broke!");
                }
            }
        }

        // Send updated inventory for all slots
        for (int i = 0; i < 10; i++)
        {
            Send(p.Stream, $"GIVE|{(int)p.Inventory[i].item}|{p.Inventory[i].count}|{p.Inventory[i].durability}\n");
        }

        Console.WriteLine($"Player {p.Id} mined {current.type} at ({x},{y},{z})");
    }

    static bool CanMineTile(TileType tile, ItemType equippedTool) => tile switch
    {
        TileType.Wood or TileType.Dirt or TileType.Sand or TileType.Grass or TileType.Plank or TileType.CraftingTable => true,
        TileType.Stone => equippedTool == ItemType.WoodPickaxe || equippedTool == ItemType.StonePickaxe || equippedTool == ItemType.CopperPickaxe,
        TileType.Copper => equippedTool == ItemType.StonePickaxe || equippedTool == ItemType.CopperPickaxe,
        TileType.Iron => equippedTool == ItemType.CopperPickaxe,
        _ => false
    };

    static ItemType TileToItem(TileType tile) => (ItemType)(int)tile;

    static void HandlePlace(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 5) return;
        if (!int.TryParse(parts[1], out int x)) return;
        if (!int.TryParse(parts[2], out int y)) return;
        if (!int.TryParse(parts[3], out int z)) return;
        if (!int.TryParse(parts[4], out int tileInt)) return;

        TileType tileType = (TileType)tileInt;
        if (!InBounds(x, y, z)) return;

        Tile current = world[x, y, z];
        if (IsSolid(current.type)) return;

        foreach (var other in players)
            if (other.X == x && other.Y == y && other.Z == z) return;

        // Ensure the player actually has the item to place (server-side authoritative)
        ItemType needed = (ItemType)tileInt;
        int slotIdx = -1;
        for (int i = 0; i < 10; i++)
        {
            if (p.Inventory[i].count > 0 && p.Inventory[i].item == needed)
            {
                slotIdx = i;
                break;
            }
        }

        if (slotIdx < 0)
        {
            // Player doesn't have the item - ignore the place request
            return;
        }

        // Consume one from the player's inventory slot
        p.Inventory[slotIdx].count--;
        if (p.Inventory[slotIdx].count <= 0)
        {
            p.Inventory[slotIdx].count = 0;
            p.Inventory[slotIdx].durability = -1;
        }

        // Place the tile and broadcast
        world[x, y, z].type = tileType;
        BroadcastTile(x, y, z, tileInt);

        // Send updated inventory for all slots to keep client in sync
        for (int i = 0; i < 10; i++)
        {
            Send(p.Stream, $"GIVE|{(int)p.Inventory[i].item}|{p.Inventory[i].count}|{p.Inventory[i].durability}\n");
        }

        Console.WriteLine($"Player {p.Id} placed {tileType} at ({x},{y},{z})");
    }

    static void HandleMoveZ(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 2) return;
        if (!int.TryParse(parts[1], out int dz)) return;

        int nz = p.Z + dz;
        if (nz < 0 || nz >= ZL) return;

        EnsureChunkGenerated(p.X / CHUNK, p.Y / CHUNK, nz / CHUNK_Z);

        Tile dest = world[p.X, p.Y, nz];
        if (IsSolid(dest.type)) return;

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

        GiveItem(p, recipe.output, recipe.outputCount, GetToolDurability(recipe.output));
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

        GiveItem(p, recipe.output, recipe.outputCount, GetToolDurability(recipe.output));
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
                while (p.Z > 0 && world[p.X, p.Y, p.Z].type == TileType.Air && !IsSolid(world[p.X, p.Y, p.Z - 1].type))
                {
                    p.Z--;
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
                int pcz = p.Z / CHUNK_Z;

                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    var key = (pcx + dx, pcy + dy, pcz + dz);
                    if (p.LoadedChunks.Contains(key)) continue;

                    p.LoadedChunks.Add(key);
                    var sb = new StringBuilder();
                    AppendChunkNoTrack(sb, key.Item1, key.Item2, key.Item3);
                    try { Send(p.Stream, sb.ToString()); } catch { }
                }
            }
        }
    }

    static void AppendChunkNoTrack(StringBuilder sb, int cx, int cy, int cz)
    {
        EnsureChunkGenerated(cx, cy, cz);
        sb.AppendLine($"CHUNK|{cx}|{cy}|{cz}");
        int ox = cx * CHUNK, oy = cy * CHUNK;
        int oz = cz * CHUNK_Z;

        for (int z = oz; z < Math.Min(ZL, oz + CHUNK_Z); z++)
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