using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace Emergent;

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

public class Game1 : Game
{
    GraphicsDeviceManager graphics;
    SpriteBatch spriteBatch;

    TcpClient client;
    NetworkStream stream;
    string readBuffer = "";

    const int W = 2048;
    const int H = 2048;
    const int Z = 64;

    Tile[,,] world = new Tile[W, H, Z];
    Dictionary<int, (int x, int y, int z)> players = new();

    Texture2D font;
    Texture2D pixel;
    int[] glyphLookup = new int[65536];

    Texture2D uiFont;
    int[] uiGlyphLookup = new int[65536];

    KeyboardState prev;
    MouseState prevMouse;

    int myId = -1;
    Vector2 camera = Vector2.Zero;
    int vw, vh;

    int facingX = 1;
    int facingY = 0;
    int viewZ = 32;

    InventorySlot[] inventory = new InventorySlot[10];
    int selectedSlot = 0;

    const int INV_MAX = 64;

    bool showCrafting = false;
    string craftingError = "";
    int craftingPage = 0;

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

    int mineTicksRemaining = 0;
    int mineTicksTotal = 0;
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
        using var uifs = File.OpenRead("Content/uiFont.png");
        uiFont = Texture2D.FromStream(GraphicsDevice, uifs);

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
      string uiOrder =
"0123456789" +
"abcdefghijklmnopqrstuvwxyz" +
"ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
"()->" +
"=︎<︎/︎ ︎";

        for (int i = 0; i < order.Length; i++)
            glyphLookup[order[i]] = i;
        for (int i = 0; i < uiOrder.Length; i++)
            uiGlyphLookup[uiOrder[i]] = i;
    }

    void Send(string msg)
    {
        byte[] data = Encoding.UTF8.GetBytes(msg + "\n");
        stream.Write(data, 0, data.Length);
    }

    (char glyph, Color color, string name) GetItemDisplay(ItemType item) => item switch
    {
        ItemType.Dirt => ('░', new Color(139, 90, 43), "Dirt"),
        ItemType.Stone => ('▓', new Color(128, 128, 128), "Stone"),
        ItemType.Wood => ('#', new Color(101, 67, 33), "Wood"),
        ItemType.Sand => ('*', new Color(255, 200, 0), "Sand"),
        ItemType.Lava => ('+', new Color(220, 60, 20), "Lava"),
        ItemType.CraftingTable => ('=', new Color(120, 80, 40), "Craft Table"),
        ItemType.Plank => ('▒', new Color(160, 100, 50), "Plank"),
        ItemType.Stick => ('I', new Color(150, 100, 50), "Stick"),
        ItemType.WoodPickaxe => ('T', new Color(180, 120, 60), "Wood Pick"),
        ItemType.StonePickaxe => ('T', new Color(150, 150, 150), "Stone Pick"),
        ItemType.Copper => ('*', new Color(184, 115, 51), "Copper"),
        ItemType.Iron => ('*', new Color(180, 180, 180), "Iron"),
        ItemType.CopperPickaxe => ('T', new Color(184, 115, 51), "Copper Pick"),
        ItemType.WoodAxe => ('♠', new Color(180, 120, 60), "Wood Axe"),
        ItemType.StoneAxe => ('♠', new Color(150, 150, 150), "Stone Axe"),
        ItemType.CopperAxe => ('♠', new Color(184, 115, 51), "Copper Axe"),
        ItemType.WoodShovel => ('♣', new Color(180, 120, 60), "Wood Shovel"),
        ItemType.StoneShovel => ('♣', new Color(150, 150, 150), "Stone Shovel"),
        ItemType.CopperShovel => ('♣', new Color(184, 115, 51), "Copper Shovel"),
        _ => ('?', Color.White, "Unknown")
    };

    (char glyph, Color color) GetTileDisplay(TileType tile) => tile switch
    {
        TileType.Dirt => ('░', new Color(139, 90, 43)),
        TileType.Stone => ('▓', new Color(128, 128, 128)),
        TileType.Wood => ('#', new Color(101, 67, 33)),
        TileType.Sand => ('*', new Color(255, 200, 0)),
        TileType.Lava => ('+', new Color(220, 60, 20)),
        TileType.CraftingTable => ('═', new Color(120, 80, 40)),
        TileType.Grass => ('.', new Color(60, 160, 60)),
        TileType.Plank => ('▒', new Color(160, 100, 50)),
        TileType.Water => ('~', new Color(50, 100, 200)),
        TileType.Copper => ('*', new Color(184, 115, 51)),
        TileType.Iron => ('*', new Color(180, 180, 180)),
        _ => (' ', Color.White)
    };

    bool IsPlaceable(ItemType item) =>
        item == ItemType.Dirt || item == ItemType.Stone || item == ItemType.Wood ||
        item == ItemType.Sand || item == ItemType.Lava || item == ItemType.CraftingTable || item == ItemType.Plank;

    TileType ItemToTile(ItemType item) => (TileType)(int)item;

    int GetMineSpeed(ItemType equippedTool, TileType targetTile)
    {
        return (targetTile, equippedTool) switch
        {

            (TileType.Stone, ItemType.WoodPickaxe) => 120,
            (TileType.Stone, ItemType.StonePickaxe) => 60,
            (TileType.Stone, ItemType.CopperPickaxe) => 50,
            (TileType.Wood or TileType.CraftingTable or TileType.Plank, ItemType.WoodAxe) => 120,
            (TileType.Wood or TileType.CraftingTable or TileType.Plank, ItemType.StoneAxe) => 60,
            (TileType.Wood or TileType.CraftingTable or TileType.Plank, ItemType.CopperAxe) => 50,

            (TileType.Copper or TileType.Iron, ItemType.StonePickaxe) => 120,
            (TileType.Copper or TileType.Iron, ItemType.CopperPickaxe) => 60,
            (TileType.Dirt or TileType.Grass or TileType.Sand, ItemType.WoodShovel) => 120,
            (TileType.Dirt or TileType.Grass or TileType.Sand, ItemType.StoneShovel) => 60,
            (TileType.Dirt or TileType.Grass or TileType.Sand, ItemType.CopperShovel) => 50,

            (TileType.Dirt or TileType.Grass or TileType.Sand, _) => 70,
            (TileType.Stone, _) => 180,
            (TileType.Copper or TileType.Iron, _) => 240,
            (TileType.Wood or TileType.CraftingTable or TileType.Plank, _) => 180,
            _ => 180,
        };
    }

   // bool CanMineTile(TileType tile, ItemType equippedTool) => tile switch
    //{
       // TileType.Wood or TileType.Dirt or TileType.Sand => true,
       // TileType.Stone => equippedTool == ItemType.WoodPickaxe || equippedTool == ItemType.StonePickaxe,
      //  TileType.Lava => equippedTool == ItemType.StonePickaxe,
     // _ => false
   // };

    void HandleCraftingInput(KeyboardState k, KeyboardState prev)
    {
        const int recipesPerPage = 9;

        if (k.IsKeyDown(Keys.OemOpenBrackets) && !prev.IsKeyDown(Keys.OemOpenBrackets))
        {
            if (craftingPage > 0) craftingPage--;
        }
        if (k.IsKeyDown(Keys.OemCloseBrackets) && !prev.IsKeyDown(Keys.OemCloseBrackets))
        {
            int totalRecipes = FullRecipes.Length;
            int totalPages = (totalRecipes + recipesPerPage - 1) / recipesPerPage;
            if (craftingPage < totalPages - 1) craftingPage++;
        }

        Keys[] numKeys = { Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7, Keys.D8, Keys.D9 };
        for (int i = 0; i < numKeys.Length; i++)
        {
            if (k.IsKeyDown(numKeys[i]) && !prev.IsKeyDown(numKeys[i]))
            {
                bool hasTable = false;
                int tx = -1, ty = -1, tz = viewZ;
                if (players.TryGetValue(myId, out var me))
                {
                    tx = me.x + facingX;
                    ty = me.y + facingY;
                    if (tx >= 0 && ty >= 0 && tx < world.GetLength(0) && ty < world.GetLength(1) && tz >= 0 && tz < world.GetLength(2))
                    {
                        hasTable = world[tx, ty, tz].type == TileType.CraftingTable;
                    }
                }

                if (!hasTable && i < BootstrapRecipes.Length)
                {
                    Send($"CRAFT_BOOTSTRAP|{i}|{tx}|{ty}|{tz}");
                    craftingError = "";
                }
                else if (hasTable)
                {
                    int recipeIndex = craftingPage * recipesPerPage + i;
                    if (recipeIndex < FullRecipes.Length)
                    {
                        Send($"CRAFT|{recipeIndex}|{tx}|{ty}|{tz}");
                        craftingError = "";
                    }
                    else
                    {
                        craftingError = "recipe doesn't exist";
                    }
                }
                else
                {
                    craftingError = "you cant do that";
                }
            }
        }
    }

    protected override void Update(GameTime gameTime)
    {
        vw = GraphicsDevice.Viewport.Width  / 16;
        vh = GraphicsDevice.Viewport.Height / 16;

        var k = Keyboard.GetState();
        var m = Mouse.GetState();

        if (k.IsKeyDown(Keys.W) && !prev.IsKeyDown(Keys.W)) Send("INPUT|0|-1");
        if (k.IsKeyDown(Keys.S) && !prev.IsKeyDown(Keys.S)) Send("INPUT|0|1");
        if (k.IsKeyDown(Keys.A) && !prev.IsKeyDown(Keys.A)) Send("INPUT|-1|0");
        if (k.IsKeyDown(Keys.D) && !prev.IsKeyDown(Keys.D)) Send("INPUT|1|0");

        if (k.IsKeyDown(Keys.Up))    { facingX =  0; facingY = -1; }
        if (k.IsKeyDown(Keys.Down))  { facingX =  0; facingY =  1; }
        if (k.IsKeyDown(Keys.Left))  { facingX = -1; facingY =  0; }
        if (k.IsKeyDown(Keys.Right)) { facingX =  1; facingY =  0; }

        if (k.IsKeyDown(Keys.OemComma) && !prev.IsKeyDown(Keys.OemComma))
            viewZ = Math.Max(0, viewZ - 1);
        if (k.IsKeyDown(Keys.OemPeriod) && !prev.IsKeyDown(Keys.OemPeriod))
            viewZ = Math.Min(Z - 1, viewZ + 1);

        if (k.IsKeyDown(Keys.PageUp) && !prev.IsKeyDown(Keys.PageUp))
            Send($"MOVE_Z|1");
        if (k.IsKeyDown(Keys.PageDown) && !prev.IsKeyDown(Keys.PageDown))
            Send($"MOVE_Z|-1");

        if (k.IsKeyDown(Keys.C) && !prev.IsKeyDown(Keys.C))
            showCrafting = !showCrafting;

        if (showCrafting)
        {
            HandleCraftingInput(k, prev);
        }

        int scrollDelta = m.ScrollWheelValue - prevMouse.ScrollWheelValue;
        if (scrollDelta > 0) selectedSlot = (selectedSlot - 1 + 10) % 10;
        if (scrollDelta < 0) selectedSlot = (selectedSlot + 1) % 10;

        Keys[] numKeys_sel = { Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7, Keys.D8, Keys.D9 };
        if (!showCrafting)
        {
            for (int i = 0; i < numKeys_sel.Length; i++)
                if (k.IsKeyDown(numKeys_sel[i]) && !prev.IsKeyDown(numKeys_sel[i]))
                    selectedSlot = i;
        }

        if (players.TryGetValue(myId, out var myPos))
        {
            int tx = myPos.x + facingX;
            int ty = myPos.y + facingY;
            int tz = viewZ;

            bool lmb     = m.LeftButton  == ButtonState.Pressed;
            bool rmb     = m.RightButton == ButtonState.Pressed;
            bool lmbPrev = prevMouse.LeftButton  == ButtonState.Pressed;
            bool rmbPrev = prevMouse.RightButton == ButtonState.Pressed;

            if (lmb && !lmbPrev)
            {
                if (inventory[selectedSlot].count > 0 && IsPlaceable(inventory[selectedSlot].item))
                {
                    TileType tileType = ItemToTile(inventory[selectedSlot].item);
                    Send($"PLACE|{tx}|{ty}|{tz}|{(int)tileType}");
                    inventory[selectedSlot].count--;
                }
            }

            if (rmb && !rmbPrev)
            {
                mineTargetX = tx;
                mineTargetY = ty;
                mineTargetZ = tz;
                ItemType tool = inventory[selectedSlot].item;
                TileType targetTile = world[tx, ty, tz].type;
                mineTicksTotal = GetMineSpeed(tool, targetTile);
                mineTicksRemaining = mineTicksTotal;
            }
            else if (rmb && (tx != mineTargetX || ty != mineTargetY || tz != mineTargetZ))
            {
                mineTicksRemaining = 0;
                mineTicksTotal = 0;
            }

            if (rmb && mineTicksRemaining > 0)
            {
                mineTicksRemaining--;
                if (mineTicksRemaining == 0)
                {
                    Send($"MINE|{mineTargetX}|{mineTargetY}|{mineTargetZ}|{selectedSlot}");
                }
            }

            if (!rmb)
            {
                mineTicksRemaining = 0;
                mineTicksTotal = 0;
            }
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
            var p = line.Split('|');
            if (p.Length < 5) return;
            if (!int.TryParse(p[1], out int x)) return;
            if (!int.TryParse(p[2], out int y)) return;
            if (!int.TryParse(p[3], out int z)) return;
            if (!int.TryParse(p[4], out int tileTypeInt)) return;

            if (x >= 0 && y >= 0 && z >= 0 && x < W && y < H && z < Z)
            {
                world[x, y, z].type = (TileType)tileTypeInt;
                world[x, y, z].metadata = 0;
            }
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
            if (p.Length < 4) return;
            ItemType itemType = (ItemType)int.Parse(p[1]);
            int count = int.Parse(p[2]);
            int durability = int.Parse(p[3]);

            int slot = -1;
            for (int i = 0; i < 10; i++)
            {
                if (inventory[i].item == itemType && inventory[i].count > 0)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
                for (int i = 0; i < 10; i++)
                    if (inventory[i].count == 0) { slot = i; break; }

            if (slot >= 0)
            {
                inventory[slot].item = itemType;
                inventory[slot].count = count;
                inventory[slot].durability = durability;
            }
            return;
        }

        if (line.StartsWith("DISCONNECT|"))
        {
            var p = line.Split('|');
            if (p.Length < 2) return;
            players.Remove(int.Parse(p[1]));
        }

        if (line.StartsWith("CRAFT_FAIL|"))
        {
            craftingError = line["CRAFT_FAIL|".Length..];
        }
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(Color.Black);
        spriteBatch.Begin(samplerState: SamplerState.PointClamp);

        int camWX = (int)camera.X - vw / 2;
        int camWY = (int)camera.Y - vh / 2;

        for (int sy = 0; sy < vh; sy++)
        for (int sx = 0; sx < vw; sx++)
        {
            int wx = camWX + sx;
            int wy = camWY + sy;
            if (wx < 0 || wy < 0 || wx >= W || wy >= H) continue;

            Tile tile = world[wx, wy, viewZ];
            if (tile.type == TileType.Air) continue;

            var (glyph, color) = GetTileDisplay(tile.type);
            DrawGlyphPx(glyph, sx * 16, sy * 16, color);
        }

        foreach (var (id, p) in players)
        {
            if (p.z != viewZ) continue;
            int sx = p.x - camWX;
            int sy = p.y - camWY;
            if (sx < 0 || sy < 0 || sx >= vw || sy >= vh) continue;
            Color col = (id == myId) ? Color.Yellow : Color.Cyan;
            DrawGlyphPx('☺', sx * 16, sy * 16, col);
        }

        if (players.TryGetValue(myId, out var me))
        {
            int tsx = me.x + facingX - camWX;
            int tsy = me.y + facingY - camWY;
            if (tsx >= 0 && tsy >= 0 && tsx < vw && tsy < vh)
                DrawGlyphPx('□', tsx * 16, tsy * 16, new Color(255, 255, 255, 200));
        }

        DrawUIString($"{me.x},{me.y},{viewZ}", 10, 10, new Color(150, 150, 150));

        if (mineTicksRemaining > 0 && players.TryGetValue(myId, out var mp))
        {
            int tsx = mp.x + facingX - camWX;
            int tsy = mp.y + facingY - camWY;
            if (tsx >= 0 && tsy >= 0 && tsx < vw && tsy < vh)
            {
                int barW = 12;
                int barH = 2;
                int progress = mineTicksTotal > 0
                    ? (int)(barW * (1.0f - mineTicksRemaining / (float)mineTicksTotal))
                    : 0;
                DrawRect(tsx * 16 + 2, tsy * 16 - 4, barW, barH, Color.Black);
                DrawRect(tsx * 16 + 2, tsy * 16 - 4, progress, barH, Color.Red);
            }
        }

        DrawHotbar();
        if (showCrafting) DrawCraftingUI();

        spriteBatch.End();
        base.Draw(gameTime);
    }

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
                DrawUIString(s, sx + slotSize - s.Length * 9 - 2, sy + slotSize - 14,
                    slot.count == INV_MAX ? Color.Yellow : Color.White, 0.75f);

                // Draw durability for tools
                if (slot.durability > 0 && (slot.item == ItemType.WoodPickaxe || slot.item == ItemType.StonePickaxe || slot.item == ItemType.CopperPickaxe))
                {
                    DrawUIString($"D:{slot.durability}", sx + 2, sy + slotSize - 14, 
                        slot.durability < 20 ? Color.Red : Color.Green, 0.5f);
                }
            }

            if (sel) DrawRectOutline(sx, sy, slotSize, slotSize, Color.White);

            DrawGlyphPx((char)('1' + i), sx + 2, sy + 2, new Color(200, 200, 200));
        }

        var sel_slot = inventory[selectedSlot];
        string slot_name = sel_slot.count > 0
            ? $"{GetItemDisplay(sel_slot.item).name} x{sel_slot.count}"
            : "[Empty]";
        DrawUIString($"{slot_name}  C=Craft  <>Layer  PgUp/PgDn=Climb  LMB=Place  RMB=Mine",
            startX, startY - 20, new Color(220, 220, 220, 200), 1.0f);
    }

   void DrawCraftingUI()
    {
        int panelW   = 320;
        int panelH   = 280;

        int screenW  = GraphicsDevice.Viewport.Width;
        int screenH  = GraphicsDevice.Viewport.Height;
        int px       = (screenW - panelW) / 2;
        int py       = (screenH - panelH) / 2;

        DrawRect(px, py, panelW, panelH, new Color(20, 20, 20, 220));
        DrawRectOutline(px, py, panelW, panelH, new Color(180, 180, 180));

        DrawUIString("CRAFTING (C to close)", px + 8, py + 8, new Color(220, 180, 80), 1.0f);

        int listY = py + 32;

        bool hasTable = false;
        if (players.TryGetValue(myId, out var me))
        {
            int tx = me.x + facingX;
            int ty = me.y + facingY;
            int tz = viewZ;
            if (tx >= 0 && ty >= 0 && tx < world.GetLength(0) && ty < world.GetLength(1) && tz >= 0 && tz < world.GetLength(2))
            {
                hasTable = world[tx, ty, tz].type == TileType.CraftingTable;
            }
        }

        const int recipesPerPage = 9;

        if (!hasTable)
        {
            DrawUIString("BOOTSTRAP (no table needed):", px + 8, listY, new Color(100, 200, 100), 0.75f);
            listY += 18;
            for (int ri = 0; ri < BootstrapRecipes.Length; ri++)
            {
                var recipe = BootstrapRecipes[ri];
                string recipeStr = $"{ri + 1}:  ";
                var inputCounts = new Dictionary<ItemType, int>();
                foreach (var inp in recipe.inputs)
                    inputCounts[inp] = inputCounts.ContainsKey(inp) ? inputCounts[inp] + 1 : 1;
                bool first = true;
                foreach (var (item, cnt) in inputCounts)
                {
                    if (!first) recipeStr += " + ";
                    if (cnt > 1) recipeStr += cnt.ToString();
                    recipeStr += GetItemDisplay(item).name;
                    first = false;
                }
                recipeStr += " → ";
                if (recipe.outputCount > 1) recipeStr += recipe.outputCount.ToString();
                recipeStr += GetItemDisplay(recipe.output).name;
                DrawUIString(recipeStr, px + 8, listY, new Color(150, 150, 150), 0.75f);
                listY += 14;
            }
        }
        else
        {
            int totalRecipes = FullRecipes.Length;
            int totalPages = (totalRecipes + recipesPerPage - 1) / recipesPerPage; // ceiling division
            
            // Clamp craftingPage to valid range
            if (craftingPage >= totalPages) craftingPage = totalPages - 1;
            if (craftingPage < 0) craftingPage = 0;

            int pageStart = craftingPage * recipesPerPage;
            int pageEnd = Math.Min(pageStart + recipesPerPage, totalRecipes);

            DrawUIString($"RECIPES: Page {craftingPage + 1}/{totalPages}  [/]=Pages", px + 8, listY, new Color(200, 200, 100), 0.75f);
            listY += 18;

            for (int ri = pageStart; ri < pageEnd; ri++)
            {
                var recipe = FullRecipes[ri];
                int displayNum = (ri - pageStart) + 1;
                string recipeStr = $"{displayNum}:  ";
                var inputCounts = new Dictionary<ItemType, int>();
                foreach (var inp in recipe.inputs)
                    inputCounts[inp] = inputCounts.ContainsKey(inp) ? inputCounts[inp] + 1 : 1;
                bool first = true;
                foreach (var (item, cnt) in inputCounts)
                {
                    if (!first) recipeStr += " + ";
                    if (cnt > 1) recipeStr += cnt.ToString();
                    recipeStr += GetItemDisplay(item).name;
                    first = false;
                }
                recipeStr += " → ";
                if (recipe.outputCount > 1) recipeStr += recipe.outputCount.ToString();
                recipeStr += GetItemDisplay(recipe.output).name;
                DrawUIString(recipeStr, px + 8, listY, new Color(150, 150, 150), 0.75f);
                listY += 14;
            }
        }

        if (!string.IsNullOrEmpty(craftingError))
        {
            DrawUIString(craftingError, px + 8, py + panelH - 24, Color.Red, 0.75f);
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

    void DrawString(string s, int px, int py, Color col, float scale = 1f)
    {
        // Keep scale stable to avoid shimmer/blur
        scale = MathF.Round(scale * 2f) / 2f;

        int advance = (int)(10 * scale); // tighter than 16px = more readable density

        // Shadow pass (improves readability massively)
        Color shadow = new Color(0, 0, 0, 180);

        for (int i = 0; i < s.Length; i++)
        {
            int x = px + i * advance;
            int y = py;

            DrawGlyphPx(s[i], x + 1, y + 1, shadow, scale);
        }

        // Main text pass
        for (int i = 0; i < s.Length; i++)
        {
            int x = px + i * advance;
            int y = py;

            DrawGlyphPx(s[i], x, y, col, scale);
        }
    }
    void DrawUIString(string s, int px, int py, Color col, float scale = 1f)
    {
        scale = MathF.Round(scale * 2f) / 2f;

        int advance = (int)(9 * scale);

        Color shadow = new Color(0, 0, 0, 180);

        for (int i = 0; i < s.Length; i++)
        {
            int x = px + i * advance;
            int y = py;

            DrawUIGlyph(s[i], x + 1, y + 1, shadow, scale);
        }

        for (int i = 0; i < s.Length; i++)
        {
            int x = px + i * advance;
            int y = py;

            DrawUIGlyph(s[i], x, y, col, scale);
        }
    }
    void DrawUIGlyph(char c, int px, int py, Color col, float scale = 1f)
    {
        int idx = (c < uiGlyphLookup.Length) ? uiGlyphLookup[c] : 0;

        int gx = idx % 32;
        int gy = idx / 32;

        spriteBatch.Draw(
            uiFont,
            new Vector2(px, py),
            new Rectangle(gx * 16, gy * 16, 16, 16),
            col,
            0f,
            Vector2.Zero,
            scale,
            SpriteEffects.None,
            0f
        );
    }

    void DrawGlyphPx(char c, int px, int py, Color col, float scale = 1f)
    {
        int idx = (c < glyphLookup.Length) ? glyphLookup[c] : 0;

        int gx = idx & 63;   // faster than %
        int gy = idx >> 6;   // faster than /

        // Quantise position to reduce shimmer/blurring at non-integer scales
        float fx = MathF.Round(px * scale);
        float fy = MathF.Round(py * scale);

        spriteBatch.Draw(
            font,
            new Vector2(fx, fy),
            new Rectangle(gx * 16, gy * 16, 16, 16),
            col,
            0f,
            Vector2.Zero,
            scale,
            SpriteEffects.None,
            0f
        );
    }

}