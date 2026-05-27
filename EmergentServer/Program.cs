using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

class Player
{
    public int Id;
    public TcpClient Client;
    public NetworkStream Stream;
    public int X, Y, Z;
    public bool Disconnected;
    public HashSet<(int, int)> LoadedChunks = new();
}

class Program
{
    const int W     = 2048;
    const int H     = 2048;
    const int ZL    = 8;
    const int CHUNK = 16;

    static char[,,] world = new char[W, H, ZL];

    static List<Player> players = new();
    static int nextId = 0;
    static object lockObj = new();

    // ─────────────────────────────────────────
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

    // ─────────────────────────────────────────
    //  World generation: flat with layers
    // ─────────────────────────────────────────
    static void GenerateWorld()
    {
        var r = new Random(1);

        // Layer structure:
        // Z=0-2: air
        // Z=3: stone (dense)
        // Z=4: surface (grass + dirt)
        // Z=5-7: air above

        for (int x = 0; x < W; x++)
        for (int y = 0; y < H; y++)
        {
            world[x, y, 0] = '▓';
            world[x, y, 1] = '▓';
            world[x, y, 2] = '▓';

            // Stone layer (deep)
            world[x, y, 3] = '▓';

            // Surface layer
            world[x, y, 4] = r.NextDouble() < 0.1 ? '#' : r.NextDouble() < 0.05 ? '░' : '.';

            // Upper air
            world[x, y, 5] = ' ';
            world[x, y, 6] = ' ';
            world[x, y, 7] = ' ';
        }

        // ── Carve rivers ──────────────────────────────────────
        int riverCount = 12;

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
                // Paint river at surface layer
                for (int ox = -1; ox <= 1; ox++)
                for (int oy = -1; oy <= 1; oy++)
                {
                    if (ox != 0 && oy != 0) continue;
                    int tx = rx + ox, ty = ry + oy;
                    if (tx >= 0 && ty >= 0 && tx < W && ty < H)
                        world[tx, ty, 4] = '~';
                }

                // Sand banks
                for (int ox = -2; ox <= 2; ox++)
                for (int oy = -2; oy <= 2; oy++)
                {
                    if (Math.Abs(ox) != 2 && Math.Abs(oy) != 2) continue;
                    if (ox != 0 && oy != 0) continue;
                    int tx = rx + ox, ty = ry + oy;
                    if (tx >= 0 && ty >= 0 && tx < W && ty < H &&
                        world[tx, ty, 4] != '~')
                        world[tx, ty, 4] = '*';
                }

                rx += (int)Math.Round(Math.Cos(heading));
                ry += (int)Math.Round(Math.Sin(heading));
                if (rx < 0 || ry < 0 || rx >= W || ry >= H) break;
                heading += (r.NextDouble() - 0.5) * 0.35;
            }
        }
    }

    // ─────────────────────────────────────────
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

        lock (lockObj) players.Add(p);

        Send(p.Stream, $"WELCOME|{p.Id}\n");
        SendWorld(p);
        Console.WriteLine($"Client {p.Id} connected at ({p.X},{p.Y},{p.Z})");
    }

    // ─────────────────────────────────────────
    static void SendWorld(Player p)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WORLD_BEGIN");

        int cx = p.X / CHUNK;
        int cy = p.Y / CHUNK;

        // Send all layers for chunks
        for (int dx = -2; dx <= 2; dx++)
        for (int dy = -2; dy <= 2; dy++)
            AppendChunk(sb, cx + dx, cy + dy, ref p.LoadedChunks);

        sb.AppendLine("WORLD_END");
        Send(p.Stream, sb.ToString());
    }

    static void AppendChunk(StringBuilder sb, int cx, int cy,
                            ref HashSet<(int,int)> loaded)
    {
        loaded.Add((cx, cy));
        sb.AppendLine($"CHUNK|{cx}|{cy}");

        int ox = cx * CHUNK;
        int oy = cy * CHUNK;

        // Send all Z layers for this chunk
        for (int z = 0; z < ZL; z++)
        {
            for (int lx = 0; lx < CHUNK; lx++)
            for (int ly = 0; ly < CHUNK; ly++)
            {
                int wx = ox + lx;
                int wy = oy + ly;
                if (wx < 0 || wy < 0 || wx >= W || wy >= H) continue;
                char c = world[wx, wy, z];
                if (c != ' ' && c != '\0')
                    sb.AppendLine($"TILE|{wx}|{wy}|{z}|{c}");
            }
        }

        sb.AppendLine("END_CHUNK");
    }

    // ─────────────────────────────────────────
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

                    if (line.StartsWith("INPUT|"))      HandleMove(p, line);
                    else if (line.StartsWith("MINE|"))   HandleMine(p, line);
                    else if (line.StartsWith("PLACE|"))  HandlePlace(p, line);
                    else if (line.StartsWith("MOVE_Z|")) HandleMoveZ(p, line);
                }

                readBuffers[p.Id] = leftover;
            }
            catch { RemovePlayer(p); }
        }
    }

    // ─────────────────────────────────────────
    //  Movement: check collision at current Z
    // ─────────────────────────────────────────
    static void HandleMove(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 3) return;
        if (!int.TryParse(parts[1], out int dx)) return;
        if (!int.TryParse(parts[2], out int dy)) return;

        int nx = Math.Clamp(p.X + dx, 0, W - 1);
        int ny = Math.Clamp(p.Y + dy, 0, H - 1);

        // Check collision at player's current Z
        char t = world[nx, ny, p.Z];
        if (IsSolid(t)) return;

        p.X = nx;
        p.Y = ny;
    }

    static bool IsSolid(char c) => c == '▓' || c == '#' ||
        c == '*' || c == '+' || c == '~';

    // ─────────────────────────────────────────
    //  Mining: now can mine grass
    // ─────────────────────────────────────────
    static void HandleMine(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 4) return;
        if (!int.TryParse(parts[1], out int x)) return;
        if (!int.TryParse(parts[2], out int y)) return;
        if (!int.TryParse(parts[3], out int z)) return;
        if (!InBounds(x, y, z)) return;

        char current = world[x, y, z];
        // Can't mine air or water
        if (current == ' ' || current == '\0' || current == '~')
            return;

        world[x, y, z] = ' '; // Empty air
        BroadcastTile(x, y, z, ' ');

        // Award item
        Send(p.Stream, $"GIVE|{current}|1\n");

        Console.WriteLine($"Player {p.Id} mined '{current}' at ({x},{y},{z})");
    }

    // ─────────────────────────────────────────
    //  Placing
    // ─────────────────────────────────────────
    static void HandlePlace(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 5) return;
        if (!int.TryParse(parts[1], out int x)) return;
        if (!int.TryParse(parts[2], out int y)) return;
        if (!int.TryParse(parts[3], out int z)) return;
        if (string.IsNullOrEmpty(parts[4])) return;

        char tile = parts[4][0];
        if (!InBounds(x, y, z)) return;

        char current = world[x, y, z];
        if (current != ' ' && current != '.' && current != '\0') return;

        // Don't place under another player
        foreach (var other in players)
            if (other.X == x && other.Y == y && other.Z == z) return;

        world[x, y, z] = tile;
        BroadcastTile(x, y, z, tile);

        Console.WriteLine($"Player {p.Id} placed '{tile}' at ({x},{y},{z})");
    }

    // ─────────────────────────────────────────
    //  Vertical movement  (MOVE_Z|delta)
    // ─────────────────────────────────────────
    static void HandleMoveZ(Player p, string line)
    {
        var parts = line.Split('|');
        if (parts.Length < 2) return;
        if (!int.TryParse(parts[1], out int dz)) return;

        int nz = p.Z + dz;
        if (nz < 0 || nz >= ZL) return;

        if (dz > 0)
        {
            // Moving up: destination must not be air
            char dest = world[p.X, p.Y, nz];
            if (dest == ' ' || dest == '\0'){
            Console.WriteLine("Dest is air"); return; }
        }
        else if (dz < 0)
        {
            // Moving down: destination must be air
            char dest = world[p.X, p.Y, nz];
            if (IsSolid(dest)){Console.WriteLine("Dest is solid"); return;}
        }

        p.Z = nz;
        Console.WriteLine($"Player {p.Id} moved to Z={nz}");
    }
    // ─────────────────────────────────────────
    //  Broadcast a single tile
    // ─────────────────────────────────────────
    static void BroadcastTile(int x, int y, int z, char tile)
    {
        byte[] data = Encoding.UTF8.GetBytes($"TILE|{x}|{y}|{z}|{tile}\n");
        for (int i = players.Count - 1; i >= 0; i--)
        {
            try   { players[i].Stream.Write(data, 0, data.Length); }
            catch { RemovePlayer(players[i]); }
        }
    }

    // ─────────────────────────────────────────
    //  Gravity: players fall through air
    // ─────────────────────────────────────────
    static void ApplyGravity()
    {
        lock (lockObj)
        {
            foreach (var p in players)
            {
                // Check if standing on solid ground
                if (p.Z > 0)
                {
                    char below = world[p.X, p.Y, p.Z - 1];
                    if (below == ' ' || below == '\0')
                    {
                        // Also check current level is not solid
                        char current = world[p.X, p.Y, p.Z];
                        if (current == ' ' || current == '\0')
                        {
                            p.Z--;
                        }
                    }
                }
            }
        }
    }

    // ─────────────────────────────────────────
    //  Chunk streaming
    // ─────────────────────────────────────────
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
                char c = world[wx, wy, z];
                if (c != ' ' && c != '\0')
                    sb.AppendLine($"TILE|{wx}|{wy}|{z}|{c}");
            }
        }

        sb.AppendLine("END_CHUNK");
    }

    // ─────────────────────────────────────────
    //  Broadcast all player positions
    // ─────────────────────────────────────────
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

    // ─────────────────────────────────────────
    //  Disconnect
    // ─────────────────────────────────────────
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

    // ─────────────────────────────────────────
    static bool InBounds(int x, int y, int z) =>
        x >= 0 && y >= 0 && z >= 0 && x < W && y < H && z < ZL;

    static void Send(NetworkStream s, string msg)
    {
        byte[] data = Encoding.UTF8.GetBytes(msg);
        s.Write(data, 0, data.Length);
    }
}