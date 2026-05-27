using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace Emergent;

// ────────────────────────────────────────────────────────
//  Item and inventory system
// ────────────────────────────────────────────────────────

enum ItemType
{
    // Placeable blocks (0-4)
    Dirt = 0,
    Stone = 1,
    Wood = 2,
    Sand = 3,
    Lava = 4,

    // Non-placeable items (5+)
    Plank = 5,
    Stick = 6,
    WoodPickaxe = 7,
    StonePickaxe = 8,
}

struct InventorySlot
{
    public ItemType item;
    public int count;
    public int durability; // max durability for tools, -1 for stackables
}

struct Recipe
{
    public ItemType[] inputs;     // 4 items for 2x2 grid
    public ItemType[] outputs;    // what you get
}

public class Game1 : Game
{
    GraphicsDeviceManager graphics;
    SpriteBatch spriteBatch;

    TcpClient client;
    NetworkStream stream;
    string readBuffer = "";

    const int W = 2048;
    const int H = 2048;
    const int Z = 8;

    char[,,] world = new char[W, H, Z];
    Dictionary<int, (int x, int y, int z)> players = new();

    Texture2D font;
    Texture2D pixel;
    int[] glyphLookup = new int[65536];

    KeyboardState prev;
    MouseState prevMouse;

    int myId = -1;
    Vector2 camera = Vector2.Zero;
    int vw, vh;

    // Facing direction
    int facingX = 1;
    int facingY = 0;

    // ── Layer/Z control ──────────────────────────────────────
    int viewZ = 4;

    // ── Inventory (hotbar + crafting) ────────────────────────
    InventorySlot[] inventory = new InventorySlot[10];
    int selectedSlot = 0;

    const int INV_MAX = 64;
    const int TOOL_DURABILITY = 100;

    // ── Crafting UI ──────────────────────────────────────────
    bool showCrafting = false;
    InventorySlot[] craftingGrid = new InventorySlot[4]; // 2x2
    InventorySlot craftingOutput = new(); // result preview

    // ── Recipes ──────────────────────────────────────────────
    static readonly Recipe[] Recipes = new[]
    {
        // 4 wood → 4 planks
        new Recipe
        {
            inputs = new[] { ItemType.Wood, ItemType.Wood, ItemType.Wood, ItemType.Wood },
            outputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Plank, ItemType.Plank }
        },

        // 4 planks → 4 sticks
        new Recipe
        {
            inputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Plank, ItemType.Plank },
            outputs = new[] { ItemType.Stick, ItemType.Stick, ItemType.Stick, ItemType.Stick }
        },

        // 3 planks + 2 sticks → wooden pickaxe
        new Recipe
        {
            inputs = new[] { ItemType.Plank, ItemType.Plank, ItemType.Plank, ItemType.Stick },
            outputs = new[] { ItemType.WoodPickaxe }
        },

        // 3 stone + 2 sticks → stone pickaxe
        new Recipe
        {
            inputs = new[] { ItemType.Stone, ItemType.Stone, ItemType.Stone, ItemType.Stick },
            outputs = new[] { ItemType.StonePickaxe }
        },
    };

    // ── Mining speed (ticks per mine) ────────────────────────
    // Bare hands = 20 ticks, wood pick = 10, stone = 5
    int mineTicksRemaining = 0;
    int mineTargetX = -1, mineTargetY = -1, mineTargetZ = -1;

    public Game1()
    {
        graphics = new GraphicsDeviceManager(this);
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        Window.AllowUserResizing = true;
    }

    protected override void Initialize()
    {
        client = new TcpClient("192.168.0.107", 7777);
        stream = client.GetStream();
        base.Initialize();
    }

    protected override void LoadContent()
    {
        spriteBatch = new SpriteBatch(GraphicsDevice);

        using var fs = File.OpenRead("Content/font.png");
        font = Texture2D.FromStream(GraphicsDevice, fs);

        pixel = new Texture2D(GraphicsDevice, 1, 1);
        pixel.SetData(new[] { Color.White });

        string order =
" ☺☻♥♦♣♠•◘○◙♂♀♪♫☼►◄↕‼¶§▬↨↑↓→←∟↔▲▼" +
" !\"#$%&'()*+,-./0123456789:;<=>?@" +
"ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
"[\\]^_`" +
"abcdefghijklmnopqrstuvwxyz" +
"{|}~⌂" +
"ÇüéâäàåçêëèïîìÄÅ" +
"ÉæÆôöòûùÿÖÜ" +
"¢£¥₧ƒ" +
"áíóúñÑªº¿⌐¬½¼¡«»" +
"░▒▓│┤╡╢╖╕╣║╗╝╜╛┐" +
"└┴┬├─┼╞╟╚╔╩╦╠═╬" +
"╧╨╤╥╙╘╒╓╫╪┘┌█▄▌▐▀" +
"αßΓπΣσµτΦΘΩδ∞φε∩" +
"≡±≥≤⌠⌡÷≈°∙·√ⁿ²■□";

        for (int i = 0; i < order.Length; i++)
            glyphLookup[order[i]] = i;

        // Initialize inventory with some starting items
        inventory[0] = new InventorySlot { item = ItemType.Wood, count = 4 };
        inventory[1] = new InventorySlot { item = ItemType.Stone, count = 2 };
    }

    void Send(string msg)
    {
        byte[] data = Encoding.UTF8.GetBytes(msg + "\n");
        stream.Write(data, 0, data.Length);
    }

    // ────────────────────────────────────────────────────────
    //  Utility: item properties
    // ────────────────────────────────────────────────────────

    (char glyph, Color color, string name) GetItemDisplay(ItemType item) => item switch
    {
        ItemType.Dirt => ('░', new Color(139, 90, 43), "Dirt"),
        ItemType.Stone => ('▓', new Color(128, 128, 128), "Stone"),
        ItemType.Wood => ('#', new Color(101, 67, 33), "Wood"),
        ItemType.Sand => ('*', new Color(255, 200, 0), "Sand"),
        ItemType.Lava => ('+', new Color(220, 60, 20), "Lava"),
        ItemType.Plank => ('▒', new Color(160, 100, 50), "Plank"),
        ItemType.Stick => ('I', new Color(150, 100, 50), "Stick"),
        ItemType.WoodPickaxe => ('T', new Color(180, 120, 60), "Wood Pick"),
        ItemType.StonePickaxe => ('⚒', new Color(150, 150, 150), "Stone Pick"),
        _ => ('?', Color.White, "Unknown")
    };

    bool IsPlaceable(ItemType item) =>
        item == ItemType.Dirt || item == ItemType.Stone || item == ItemType.Wood ||
        item == ItemType.Sand || item == ItemType.Lava;

    char ItemToChar(ItemType item) => GetItemDisplay(item).glyph;

    int GetMineSpeed(ItemType equippedTool) => equippedTool switch
    {
        ItemType.WoodPickaxe => 10,
        ItemType.StonePickaxe => 5,
        _ => 20  // bare hands
    };

    // ─────────────────────────────────────────────────────────
    //  Crafting logic
    // ─────────────────────────────────────────────────────────

    void HandleCraftingInput(MouseState m, MouseState prevMouse)
    {
        int slotSize = 48;
        int pad = 6;
        int screenW = GraphicsDevice.Viewport.Width;
        int screenH = GraphicsDevice.Viewport.Height;
        int panelW = slotSize * 4 + pad * 5 + 40;
        int panelH = slotSize * 2 + pad * 3 + 120;
        int px = (screenW - panelW) / 2;
        int py = (screenH - panelH) / 2;

        int gridX = px + pad;
        int gridY = py + pad + 24;

        bool clicked = m.LeftButton == ButtonState.Pressed && prevMouse.LeftButton == ButtonState.Released;

        // Click on crafting grid slots to add items
        for (int gy = 0; gy < 2; gy++)
        for (int gx = 0; gx < 2; gx++)
        {
            int idx = gy * 2 + gx;
            int sx = gridX + gx * (slotSize + pad);
            int sy = gridY + gy * (slotSize + pad);

            if (clicked && m.X >= sx && m.X < sx + slotSize && m.Y >= sy && m.Y < sy + slotSize)
            {
                // Move selected item to crafting grid
                if (inventory[selectedSlot].count > 0)
                {
                    craftingGrid[idx] = inventory[selectedSlot];
                    craftingGrid[idx].count = 1;
                }
            }
        }

        // Check for matching recipes
        CheckRecipes();

        // Click on output to craft
        int arrowX = gridX + 2 * (slotSize + pad) + slotSize + 12;
        int outX = arrowX + 24;
        int outY = gridY;
        if (clicked && m.X >= outX && m.X < outX + slotSize && m.Y >= outY && m.Y < outY + slotSize)
        {
            if (craftingOutput.count > 0)
            {
                // Execute craft
                for (int i = 0; i < 4; i++)
                    craftingGrid[i] = new();

                // Add output to inventory
                int slot = -1;
                for (int i = 0; i < inventory.Length; i++)
                {
                    if (inventory[i].item == craftingOutput.item && inventory[i].count > 0)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0)
                    for (int i = 0; i < inventory.Length; i++)
                        if (inventory[i].count == 0) { slot = i; break; }

                if (slot >= 0)
                {
                    inventory[slot].item = craftingOutput.item;
                    inventory[slot].count = Math.Min(INV_MAX, inventory[slot].count + 1);
                }

                craftingOutput = new();
            }
        }
    }

    void CheckRecipes()
    {
        craftingOutput = new();

        foreach (var recipe in Recipes)
        {
            // Check if recipe matches (in any order for 2x2)
            List<ItemType> gridItems = new();
            foreach (var slot in craftingGrid)
                if (slot.count > 0)
                    gridItems.Add(slot.item);

            if (gridItems.Count != recipe.inputs.Length) continue;

            // Simple check: all items match
            var recipeInputs = new List<ItemType>(recipe.inputs);
            bool matches = true;
            foreach (var item in gridItems)
            {
                if (!recipeInputs.Contains(item))
                {
                    matches = false;
                    break;
                }
                recipeInputs.Remove(item);
            }

            if (matches)
            {
                // Output first item from recipe
                craftingOutput.item = recipe.outputs[0];
                craftingOutput.count = 1;
                break;
            }
        }
    }

    // ────────────────────────────────────────────────────────
    //  Update
    // ────────────────────────────────────────────────────────

    protected override void Update(GameTime gameTime)
    {
        vw = GraphicsDevice.Viewport.Width  / 16;
        vh = GraphicsDevice.Viewport.Height / 16;

        var k = Keyboard.GetState();
        var m = Mouse.GetState();

        // --- Movement (WASD) ---
        if (k.IsKeyDown(Keys.W) && !prev.IsKeyDown(Keys.W)) Send("INPUT|0|-1");
        if (k.IsKeyDown(Keys.S) && !prev.IsKeyDown(Keys.S)) Send("INPUT|0|1");
        if (k.IsKeyDown(Keys.A) && !prev.IsKeyDown(Keys.A)) Send("INPUT|-1|0");
        if (k.IsKeyDown(Keys.D) && !prev.IsKeyDown(Keys.D)) Send("INPUT|1|0");

        // --- Facing direction (Arrow keys) ---
        if (k.IsKeyDown(Keys.Up))    { facingX =  0; facingY = -1; }
        if (k.IsKeyDown(Keys.Down))  { facingX =  0; facingY =  1; }
        if (k.IsKeyDown(Keys.Left))  { facingX = -1; facingY =  0; }
        if (k.IsKeyDown(Keys.Right)) { facingX =  1; facingY =  0; }

        // --- Layer scroll (< and >) ---
        if (k.IsKeyDown(Keys.OemComma) && !prev.IsKeyDown(Keys.OemComma))
            viewZ = Math.Max(0, viewZ - 1);
        if (k.IsKeyDown(Keys.OemPeriod) && !prev.IsKeyDown(Keys.OemPeriod))
            viewZ = Math.Min(Z - 1, viewZ + 1);

        // --- Vertical movement (Page Up / Page Down) ---
        if (k.IsKeyDown(Keys.PageUp) && !prev.IsKeyDown(Keys.PageUp))
            Send($"MOVE_Z|1");
        if (k.IsKeyDown(Keys.PageDown) && !prev.IsKeyDown(Keys.PageDown))
            Send($"MOVE_Z|-1");

        // --- Toggle crafting (C) ---
        if (k.IsKeyDown(Keys.C) && !prev.IsKeyDown(Keys.C))
            showCrafting = !showCrafting;

        // --- Crafting interactions ---
        if (showCrafting)
        {
            HandleCraftingInput(m, prevMouse);
        }

        // --- Hotbar scroll ---
        int scrollDelta = m.ScrollWheelValue - prevMouse.ScrollWheelValue;
        if (scrollDelta > 0) selectedSlot = (selectedSlot - 1 + 10) % 10;
        if (scrollDelta < 0) selectedSlot = (selectedSlot + 1) % 10;

        // --- Number keys 1-9 ---
        Keys[] numKeys = { Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7, Keys.D8, Keys.D9 };
        for (int i = 0; i < numKeys.Length; i++)
            if (k.IsKeyDown(numKeys[i]) && !prev.IsKeyDown(numKeys[i]))
                selectedSlot = i;

        // --- Mining / Placing ---
        if (players.TryGetValue(myId, out var myPos))
        {
            int tx = myPos.x + facingX;
            int ty = myPos.y + facingY;
            int tz = viewZ;

            bool lmb     = m.LeftButton  == ButtonState.Pressed;
            bool rmb     = m.RightButton == ButtonState.Pressed;
            bool lmbPrev = prevMouse.LeftButton  == ButtonState.Pressed;
            bool rmbPrev = prevMouse.RightButton == ButtonState.Pressed;

            // Left click = PLACE
            if (lmb && !lmbPrev)
            {
                if (inventory[selectedSlot].count > 0 &&
                    IsPlaceable(inventory[selectedSlot].item))
                {
                    char tileChar = ItemToChar(inventory[selectedSlot].item);
                    Send($"PLACE|{tx}|{ty}|{tz}|{tileChar}");
                    inventory[selectedSlot].count--;
                }
            }

            // Right click = START MINING (hold to continue)
            if (rmb && !rmbPrev)
            {
                mineTargetX = tx;
                mineTargetY = ty;
                mineTargetZ = tz;
                ItemType tool = inventory[selectedSlot].item;
                mineTicksRemaining = GetMineSpeed(tool);
            }
            else if (rmb && (tx != mineTargetX || ty != mineTargetY || tz != mineTargetZ))
            {
                // Target moved, reset
                mineTicksRemaining = 0;
            }

            // Tick down mining
            if (rmb && mineTicksRemaining > 0)
            {
                mineTicksRemaining--;
                if (mineTicksRemaining == 0)
                {
                    Send($"MINE|{mineTargetX}|{mineTargetY}|{mineTargetZ}");
                }
            }

            if (!rmb)
                mineTicksRemaining = 0;
        }

        prev      = k;
        prevMouse = m;

        DrainNetwork();
        base.Update(gameTime);
    }

    void DrainNetwork()
    {
        while (stream.DataAvailable)
        {
            byte[] buf = new byte[65536];
            int len = stream.Read(buf, 0, buf.Length);
            if (len == 0) break;
            readBuffer += Encoding.UTF8.GetString(buf, 0, len);
        }

        int nl;
        while ((nl = readBuffer.IndexOf('\n')) >= 0)
        {
            string line = readBuffer[..nl];
            readBuffer  = readBuffer[(nl + 1)..];
            ProcessLine(line);
        }
    }

    void ProcessLine(string line)
    {
        if (line.Length == 0) return;

        if (line.StartsWith("WELCOME|"))
        {
            myId = int.Parse(line.Split('|')[1]);
            return;
        }

        if (line == "WORLD_BEGIN" || line == "WORLD_END" ||
            line.StartsWith("CHUNK|") || line == "END_CHUNK") return;

        if (line.StartsWith("TILE|"))
        {
            int i1 = line.IndexOf('|', 5);
            int i2 = line.IndexOf('|', i1 + 1);
            int i3 = line.IndexOf('|', i2 + 1);
            if (i3 < 0 || i3 + 1 >= line.Length) return;

            int x = int.Parse(line.AsSpan(5,    i1 - 5));
            int y = int.Parse(line.AsSpan(i1+1, i2 - i1 - 1));
            int z = int.Parse(line.AsSpan(i2+1, i3 - i2 - 1));
            char c = line[i3 + 1];

            if (x >= 0 && y >= 0 && z >= 0 && x < W && y < H && z < Z)
                world[x, y, z] = c;
            return;
        }

        if (line.StartsWith("PLAYER|"))
        {
            var p = line.Split('|');
            if (p.Length < 5) return;
            int id = int.Parse(p[1]);
            int x  = int.Parse(p[2]);
            int y  = int.Parse(p[3]);
            int z  = int.Parse(p[4]);
            players[id] = (x, y, z);
            if (id == myId) { camera.X = x; camera.Y = y; }
            return;
        }

        if (line.StartsWith("GIVE|"))
        {
            var p = line.Split('|');
            if (p.Length < 3) return;
            char tile  = p[1][0];
            int  count = int.Parse(p[2]);

            // Find which item this char represents
            ItemType? itemType = null;
            foreach (ItemType it in Enum.GetValues(typeof(ItemType)))
            {
                if (ItemToChar(it) == tile)
                {
                    itemType = it;
                    break;
                }
            }

            if (itemType.HasValue)
            {
                // Find empty or matching slot
                int slot = -1;
                for (int i = 0; i < inventory.Length; i++)
                {
                    if (inventory[i].item == itemType.Value && inventory[i].count > 0)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0)
                    for (int i = 0; i < inventory.Length; i++)
                        if (inventory[i].count == 0) { slot = i; break; }

                if (slot >= 0)
                {
                    inventory[slot].item = itemType.Value;
                    inventory[slot].count = Math.Min(INV_MAX, inventory[slot].count + count);
                }
            }
            return;
        }

        if (line.StartsWith("DISCONNECT|"))
        {
            var p = line.Split('|');
            if (p.Length < 2) return;
            players.Remove(int.Parse(p[1]));
        }
    }

    // ────────────────────────────────────────────────────────
    //  Draw
    // ────────────────────────────────────────────────────────

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(Color.Black);
        spriteBatch.Begin(samplerState: SamplerState.PointClamp);

        int camWX = (int)camera.X - vw / 2;
        int camWY = (int)camera.Y - vh / 2;

        // --- World tiles at current viewZ ---
        for (int sy = 0; sy < vh; sy++)
        for (int sx = 0; sx < vw; sx++)
        {
            int wx = camWX + sx;
            int wy = camWY + sy;
            if (wx < 0 || wy < 0 || wx >= W || wy >= H) continue;

            char c = world[wx, wy, viewZ];
            if (c == ' ' || c == '\0') continue;

            DrawGlyphPx(c, sx * 16, sy * 16, TileColor(c));
        }

        // --- Players ---
        foreach (var (id, p) in players)
        {
            if (p.z != viewZ) continue;
            int sx = p.x - camWX;
            int sy = p.y - camWY;
            if (sx < 0 || sy < 0 || sx >= vw || sy >= vh) continue;
            Color col = (id == myId) ? Color.Yellow : Color.Cyan;
            DrawGlyphPx('☺', sx * 16, sy * 16, col);
        }

        // --- Facing indicator ---
        if (players.TryGetValue(myId, out var me))
        {
            int tsx = me.x + facingX - camWX;
            int tsy = me.y + facingY - camWY;
            if (tsx >= 0 && tsy >= 0 && tsx < vw && tsy < vh)
                DrawGlyphPx('□', tsx * 16, tsy * 16, new Color(255, 255, 255, 200));
        }

        // --- Layer indicator ---
        DrawString($"{me.x},{me.y},{viewZ}", 10, 10, new Color(150, 150, 150));

        // --- Mining progress bar ---
        if (mineTicksRemaining > 0 && players.TryGetValue(myId, out var mp))
        {
            int tsx = mp.x + facingX - camWX;
            int tsy = mp.y + facingY - camWY;
            if (tsx >= 0 && tsy >= 0 && tsx < vw && tsy < vh)
            {
                int barW = 12;
                int barH = 2;
                int progress = (int)(barW * (1.0f - mineTicksRemaining / 20.0f));
                DrawRect(tsx * 16 + 2, tsy * 16 - 4, barW, barH, Color.Black);
                DrawRect(tsx * 16 + 2, tsy * 16 - 4, progress, barH, Color.Red);
            }
        }

        // --- UI ---
        DrawHotbar();
        if (showCrafting) DrawCraftingUI();

        spriteBatch.End();
        base.Draw(gameTime);
    }

    Color TileColor(char c) => c switch
    {
        '░' => new Color(139, 90,  43),
        '▒' => new Color(100, 70,  30),
        '▓' => new Color(128, 128, 128),
        '.' => new Color(60,  160,  60),
        '#' => new Color(101,  67,  33),
        '~' => new Color(64,  164, 223),
        '*' => new Color(255, 200,   0),
        '+' => new Color(220,  60,  20),
        _   => Color.White
    };

    void DrawHotbar()
    {
        int slotSize = 40;
        int pad      = 4;
        int barW     = 10 * (slotSize + pad) + pad;
        int barH     = slotSize + pad * 2;
        int screenW  = GraphicsDevice.Viewport.Width;
        int screenH  = GraphicsDevice.Viewport.Height;

        int startX = (screenW - barW) / 2;
        int startY = screenH - barH - 8;

        DrawRect(startX, startY, barW, barH, new Color(0, 0, 0, 180));

        for (int i = 0; i < 10; i++)
        {
            int sx = startX + pad + i * (slotSize + pad);
            int sy = startY + pad;
            bool sel = (i == selectedSlot);

            DrawRect(sx, sy, slotSize, slotSize,
                sel ? new Color(255,255,255,80) : new Color(255,255,255,25));

            var slot = inventory[i];
            if (slot.count > 0)
            {
                var (glyph, col, _) = GetItemDisplay(slot.item);
                DrawGlyphPx(glyph, sx + (slotSize - 16) / 2, sy + (slotSize - 16) / 2, col);

                string s = slot.count.ToString();
                DrawString(s, sx + slotSize - s.Length * 9 - 2, sy + slotSize - 14,
                    slot.count == INV_MAX ? Color.Yellow : Color.White);
            }

            if (sel) DrawRectOutline(sx, sy, slotSize, slotSize, Color.White);

            DrawGlyphPx((char)('1' + i), sx + 2, sy + 2, new Color(200, 200, 200));
        }

        var sel_slot = inventory[selectedSlot];
        string slot_name = sel_slot.count > 0
            ? $"{GetItemDisplay(sel_slot.item).name} x{sel_slot.count}"
            : "[Empty]";
        DrawString($"{slot_name}  C=Craft  <>Layer  PgUp/PgDn=Climb  LMB=Place  RMB=Mine",
            startX, startY - 20, new Color(220, 220, 220, 200));
    }

    void DrawCraftingUI()
    {
        int slotSize = 48;
        int pad      = 6;
        int panelW   = slotSize * 4 + pad * 5 + 40;
        int panelH   = slotSize * 2 + pad * 3 + 120;

        int screenW  = GraphicsDevice.Viewport.Width;
        int screenH  = GraphicsDevice.Viewport.Height;
        int px       = (screenW - panelW) / 2;
        int py       = (screenH - panelH) / 2;

        DrawRect(px, py, panelW, panelH, new Color(20, 20, 20, 220));
        DrawRectOutline(px, py, panelW, panelH, new Color(180, 180, 180));

        DrawString("CRAFTING (C to close)", px + pad, py + pad, new Color(220, 180, 80));

        int gridX = px + pad;
        int gridY = py + pad + 24;

        // 2x2 crafting grid
        for (int gy = 0; gy < 2; gy++)
        for (int gx = 0; gx < 2; gx++)
        {
            int idx = gy * 2 + gx;
            int sx = gridX + gx * (slotSize + pad);
            int sy = gridY + gy * (slotSize + pad);

            DrawRect(sx, sy, slotSize, slotSize, new Color(255,255,255,30));
            DrawRectOutline(sx, sy, slotSize, slotSize, new Color(120,120,120));

            var slot = craftingGrid[idx];
            if (slot.count > 0)
            {
                var (glyph, col, _) = GetItemDisplay(slot.item);
                DrawGlyphPx(glyph, sx + (slotSize - 16) / 2, sy + (slotSize - 16) / 2, col);
                DrawString(slot.count.ToString(), sx + 2, sy + 2, Color.White);
            }
        }

        // Arrow "→"
        int arrowX = gridX + 2 * (slotSize + pad) + slotSize + 12;
        int arrowY = gridY + slotSize / 2;
        DrawGlyphPx('→', arrowX, arrowY, Color.White);

        // Output slot
        int outX = arrowX + 24;
        int outY = gridY;
        DrawRect(outX, outY, slotSize, slotSize, new Color(255,255,100,50));
        DrawRectOutline(outX, outY, slotSize, slotSize, new Color(200,200,0));

        if (craftingOutput.count > 0)
        {
            var (glyph, col, _) = GetItemDisplay(craftingOutput.item);
            DrawGlyphPx(glyph, outX + (slotSize - 16) / 2, outY + (slotSize - 16) / 2, col);
            DrawString(craftingOutput.count.ToString(), outX + 2, outY + 2, Color.White);
        }

        // Recipe list
        int listY = gridY + slotSize + pad + 20;
        DrawString("RECIPES:", px + pad, listY, new Color(200, 200, 100));
        listY += 16;

        for (int ri = 0; ri < Recipes.Length; ri++)
        {
            var recipe = Recipes[ri];
            string recipeStr = "  ";
            for (int i = 0; i < recipe.inputs.Length; i++)
            {
                if (recipe.inputs[i] == ItemType.Wood && i == 0) recipeStr += "4x";
                recipeStr += recipe.inputs[i].ToString()[0];
                if (i < recipe.inputs.Length - 1) recipeStr += "+";
            }
            recipeStr += " → ";
            for (int i = 0; i < recipe.outputs.Length; i++)
            {
                if (recipe.outputs[i] == ItemType.Stick && i == 0) recipeStr += "4x";
                recipeStr += recipe.outputs[i].ToString()[0];
                if (i < recipe.outputs.Length - 1) recipeStr += "+";
            }

            DrawString(recipeStr, px + pad, listY, new Color(150, 150, 150));
            listY += 12;
        }
    }

    void DrawRect(int x, int y, int w, int h, Color col)
        => spriteBatch.Draw(pixel, new Rectangle(x, y, w, h), col);

    void DrawRectOutline(int x, int y, int w, int h, Color col)
    {
        DrawRect(x,         y,         w, 1, col);
        DrawRect(x,         y + h - 1, w, 1, col);
        DrawRect(x,         y,         1, h, col);
        DrawRect(x + w - 1, y,         1, h, col);
    }

    void DrawString(string s, int px, int py, Color col)
    {
        for (int i = 0; i < s.Length; i++)
            DrawGlyphPx(s[i], px + i * 8, py, col);
    }

    void DrawGlyphPx(char c, int px, int py, Color col)
    {
        int idx  = (c < glyphLookup.Length) ? glyphLookup[c] : 0;
        int gx   = idx % 64;
        int gy   = idx / 64;
        spriteBatch.Draw(font,
            new Vector2(px, py),
            new Rectangle(gx * 16, gy * 16, 16, 16),
            col);
    }
}