using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherKit.Game;
using Dalamud.Bindings.ImGui;

namespace AetherKit.UI;

/// <summary>
/// 這一幀面板要用的遊戲資料。同一幀裡算寬度、排版、繪製都用同一份，不重讀。
/// </summary>
public sealed class PanelFrame
{
    private List<GearsetEntry>? gearsets;
    private List<EmoteEntry>? history;
    private List<EmoteEntry>? favorites;

    public PanelFrame(Plugin plugin) => Plugin = plugin;

    public Plugin Plugin { get; }

    public TopBarConfig Config => Plugin.Config.TopBar;

    public List<GearsetEntry> Gearsets => gearsets ??= PanelContent.Gearsets();
    public List<EmoteEntry> EmoteHistory => history ??= PanelContent.EmoteHistory();
    public List<EmoteEntry> EmoteFavorites => favorites ??= PanelContent.EmoteFavorites();
}

/// <summary>分區排好的樣子：每一格、每個標題的位置（相對分區左上角），與整個分區的大小。</summary>
public sealed class SectionLayout
{
    public Vector2 Size { get; set; }

    /// <summary>一格：位置、大小、怎麼畫（畫的時候游標已經放在左上角）。</summary>
    public List<(Vector2 Offset, Vector2 Size, Action<Vector2> Draw)> Cells { get; } = new();

    /// <summary>標題；Line 有值 = 底下畫一條那麼寬的線（職能小組標題）。</summary>
    public List<(Vector2 Offset, string Text, float? Line)> Titles { get; } = new();

    /// <summary>淡色提示字（例如「拖到這裡」）。</summary>
    public List<(Vector2 Offset, string Text)> Hints { get; } = new();

    /// <summary>格子都畫完後呼叫，參數是分區左上角的螢幕座標：登記整塊區域的拖曳落點。</summary>
    public Action<Vector2>? Targets { get; set; }
}

/// <summary>面板裡的一個分區。</summary>
public abstract class Section
{
    protected Section(string title) => Title = title;

    public string Title { get; }

    /// <summary>分區裡最寬的一格要多寬。整個面板用同一個格寬，格子才對齊。</summary>
    public abstract float ItemWidth(PanelFrame frame);

    public abstract SectionLayout Layout(PanelFrame frame, float itemWidth);

    protected static Theme Theme => Plugin.Instance.Config.Theme;

    /// <summary>一般的格線：標題在上，格子由左到右、由上到下。</summary>
    protected static SectionLayout Grid(string title, int count, int columns, float itemWidth, Func<int, Action<Vector2>> draw,
        string? emptyHint = null)
    {
        var theme = Theme;
        var layout = new SectionLayout();
        var y = 0f;

        if (title.Length > 0)
        {
            layout.Titles.Add((Vector2.Zero, title, null));
            y += Paint.TitleHeight;
        }

        columns = Math.Max(1, columns);
        var cell = new Vector2(itemWidth, theme.RowHeight);

        for (var i = 0; i < count; i++)
        {
            var offset = new Vector2(i % columns * (itemWidth + theme.Gap), y + i / columns * (theme.RowHeight + theme.Gap));
            layout.Cells.Add((offset, cell, draw(i)));
        }

        var rows = (count + columns - 1) / columns;
        var height = y + rows * theme.RowHeight + Math.Max(0, rows - 1) * theme.Gap;

        if (count == 0 && emptyHint != null)
        {
            layout.Hints.Add((new Vector2(theme.Padding, y + (theme.RowHeight - ImGui.GetTextLineHeight()) / 2f), emptyHint));
            height = y + theme.RowHeight;
        }

        layout.Size = new Vector2(columns * itemWidth + (columns - 1) * theme.Gap, height);
        return layout;
    }

    protected static float Widest(IEnumerable<ActionItem> faces) =>
        faces.Select(Paint.ItemWidth).DefaultIfEmpty(0f).Max();
}

/// <summary>寫死的幾格（指令、開關、選項）。</summary>
public sealed class FixedSection : Section
{
    private readonly Cell[] cells;
    private readonly int columns;

    public FixedSection(string title, params Cell[] cells) : this(title, 1, cells) { }

    public FixedSection(string title, int columns, params Cell[] cells) : base(title)
    {
        this.cells = cells;
        this.columns = columns;
    }

    public IEnumerable<Cell> Cells => cells;

    public override float ItemWidth(PanelFrame frame) => cells.Select(c => c.NaturalWidth()).DefaultIfEmpty(0f).Max();

    public override SectionLayout Layout(PanelFrame frame, float itemWidth) =>
        Grid(Title, cells.Length, columns, itemWidth, i => cells[i].Draw);
}

// ── 情感動作 ─────────────────────────────────────────────

/// <summary>拖曳中的情感動作。PinIndex = 從自訂區拖出來的第幾個，-1 = 從別的分區拖出來。</summary>
public sealed record EmoteDrag(ushort Id, int PinIndex);

/// <summary>從遊戲讀的情感動作清單（最近使用、常用）。點一下做動作，可以拖進自訂區。</summary>
public sealed class EmoteListSection : Section
{
    private readonly Func<PanelFrame, List<EmoteEntry>> source;
    private readonly int columns;

    public EmoteListSection(string title, Func<PanelFrame, List<EmoteEntry>> source, int columns = 1) : base(title)
    {
        this.source = source;
        this.columns = columns;
    }

    public override float ItemWidth(PanelFrame frame) => Widest(source(frame).Select(e => e.Face));

    public override SectionLayout Layout(PanelFrame frame, float itemWidth)
    {
        var emotes = source(frame);
        var layout = Grid(Title, emotes.Count, columns, itemWidth, i => size => DrawEmote(frame, emotes[i], -1, size), "（沒有）");

        // 從自訂區拖到這裡 = 移出自訂區
        layout.Targets = origin => PanelDrag.Target<EmoteDrag>(origin, origin + layout.Size,
            drag => EmotePins.Remove(frame, drag.Id), drag => drag.PinIndex >= 0);

        return layout;
    }

    internal static void DrawEmote(PanelFrame frame, EmoteEntry emote, int pinIndex, Vector2 size)
    {
        if (Paint.Item("emote", emote.Face, size, ItemStyle.IconAndText) && !Paint.WasDragged())
            frame.Plugin.Executor.Emote(emote.Id);

        PanelDrag.Source(new EmoteDrag(emote.Id, pinIndex), emote.Face.Label);
    }
}

/// <summary>情感動作的自訂區：寫死的幾個指令，加上從其他分區拖進來的情感動作。</summary>
public sealed class EmotePinSection : Section
{
    private const string Hint = "把情感動作拖到這裡";

    private readonly CommandCell[] fixedCells;

    public EmotePinSection(string title, params CommandCell[] fixedCells) : base(title) => this.fixedCells = fixedCells;

    private static List<EmoteEntry> Pinned(PanelFrame frame) => PanelContent.Emotes(frame.Config.EmotePins ?? new List<uint>());

    public override float ItemWidth(PanelFrame frame) => Math.Max(
        Math.Max(fixedCells.Select(c => c.NaturalWidth()).DefaultIfEmpty(0f).Max(), Widest(Pinned(frame).Select(e => e.Face))),
        ImGui.CalcTextSize(Hint).X + Theme.Padding * 2);

    public override SectionLayout Layout(PanelFrame frame, float itemWidth)
    {
        var pinned = Pinned(frame);
        var hint = pinned.Count == 0 ? 1 : 0;
        var count = fixedCells.Length + pinned.Count + hint;

        var layout = Grid(Title, count, 1, itemWidth, i =>
        {
            if (i < fixedCells.Length) return fixedCells[i].Draw;

            var pin = i - fixedCells.Length;
            if (pin >= pinned.Count) return DrawHint;

            return size =>
            {
                EmoteListSection.DrawEmote(frame, pinned[pin], pin, size);

                // 放在這一格上 = 插到它前面
                PanelDrag.Target<EmoteDrag>(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
                    drag => EmotePins.Insert(frame, drag.Id, pin));
            };
        });

        // 放在分區其他地方 = 加到最後
        layout.Targets = origin => PanelDrag.Target<EmoteDrag>(origin, origin + layout.Size,
            drag => EmotePins.Insert(frame, drag.Id, int.MaxValue));

        return layout;
    }

    private static void DrawHint(Vector2 size)
    {
        var theme = Theme;
        var min = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();

        ImGui.Dummy(size);
        draw.AddRect(min, min + size, Paint.Color(theme.ChipBorder), theme.Rounding);
        draw.AddText(min + new Vector2(theme.Padding, (size.Y - ImGui.GetTextLineHeight()) / 2f), Paint.Color(theme.TextMuted), Hint);
    }
}

internal static class EmotePins
{
    public static void Insert(PanelFrame frame, ushort id, int at)
    {
        var pins = frame.Config.EmotePins ??= new List<uint>();

        var existing = pins.IndexOf(id);
        if (existing >= 0)
        {
            pins.RemoveAt(existing);
            if (existing < at) at--;
        }

        pins.Insert(Math.Clamp(at, 0, pins.Count), id);
        frame.Plugin.Save();
    }

    public static void Remove(PanelFrame frame, ushort id)
    {
        if (frame.Config.EmotePins?.Remove(id) == true)
            frame.Plugin.Save();
    }
}

// ── 套裝 ─────────────────────────────────────────────────

/// <summary>拖曳中的套裝。PinIndex = 從自訂欄拖出來的第幾個，-1 = 從職能小組拖出來。</summary>
public sealed record GearsetDrag(string Name, uint Job, int PinIndex);

/// <summary>
/// 套裝列表：像遊戲的職業頁，職能小組擺法寫死（左坦克近戰、中治療遠程、右生產採集），
/// 最右邊多一欄「自訂」。拖進自訂欄的套裝不再出現在左邊；拖回左邊就移出自訂欄。
/// 自訂欄用名稱＋職業認套裝，改名或換職業就對不上，自動回到左邊。
/// </summary>
public sealed class GearsetSection : Section
{
    private const string PinTitle = "自訂";
    private const string Hint = "拖到這裡";

    private static readonly JobRole[][] RoleColumns =
    {
        new[] { JobRole.Tank, JobRole.Melee },
        new[] { JobRole.Healer, JobRole.PhysicalRanged, JobRole.MagicalRanged },
        new[] { JobRole.Crafter, JobRole.Gatherer }
    };

    public GearsetSection() : base(string.Empty) { }

    public override float ItemWidth(PanelFrame frame) => Widest(frame.Gearsets.Select(g => g.Face));

    public override SectionLayout Layout(PanelFrame frame, float itemWidth)
    {
        var theme = Theme;
        var layout = new SectionLayout();
        var gearsets = frame.Gearsets;
        var pins = frame.Config.GearsetPins;

        PrunePins(frame, gearsets);

        var pinned = new List<GearsetEntry>();
        foreach (var pin in pins)
        {
            if (Find(gearsets, pin.Name, pin.Job) is { } entry)
                pinned.Add(entry);
        }

        var columnStep = itemWidth + theme.Gap;
        var rowStep = theme.RowHeight + theme.Gap;
        var cell = new Vector2(itemWidth, theme.RowHeight);
        var x = 0f;
        var height = 0f;

        // 職能小組：沒有套裝的小組不顯示，整欄都沒有的欄也不佔位置
        foreach (var column in RoleColumns)
        {
            var y = 0f;

            foreach (var role in column)
            {
                var members = gearsets.Where(g => g.Role == role && !pinned.Any(p => p.Index == g.Index)).ToList();
                if (members.Count == 0) continue;

                layout.Titles.Add((new Vector2(x, y), RoleName(role), itemWidth));
                y += Paint.TitleHeight;

                foreach (var member in members)
                {
                    var entry = member;
                    layout.Cells.Add((new Vector2(x, y), cell, size => DrawGearset(frame, entry, -1, size)));
                    y += rowStep;
                }

                y += theme.BlockGap - theme.Gap;
            }

            if (y == 0) continue;

            height = MathF.Max(height, y - theme.BlockGap);
            x += columnStep;
        }

        var autoWidth = MathF.Max(0, x - theme.Gap);

        // 自訂欄：跟左邊隔開一點
        var pinX = x + theme.Gap;
        var pinY = 0f;

        layout.Titles.Add((new Vector2(pinX, pinY), PinTitle, itemWidth));
        pinY += Paint.TitleHeight;

        for (var i = 0; i < pinned.Count; i++)
        {
            var entry = pinned[i];
            var index = i;
            layout.Cells.Add((new Vector2(pinX, pinY), cell, size =>
            {
                DrawGearset(frame, entry, index, size);

                // 放在這一格上 = 插到它前面
                PanelDrag.Target<GearsetDrag>(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
                    drag => InsertPin(frame, drag, index));
            }));
            pinY += rowStep;
        }

        if (pinned.Count == 0)
        {
            layout.Hints.Add((new Vector2(pinX + theme.Padding, pinY + (theme.RowHeight - ImGui.GetTextLineHeight()) / 2f), Hint));
            pinY += rowStep;
        }

        height = MathF.Max(height, pinY - theme.Gap);
        layout.Size = new Vector2(pinX + itemWidth, height);

        layout.Targets = origin =>
        {
            // 自訂欄的空白處 = 加到最後
            var pinMin = origin + new Vector2(pinX, 0);
            PanelDrag.Target<GearsetDrag>(pinMin, pinMin + new Vector2(itemWidth, height),
                drag => InsertPin(frame, drag, int.MaxValue));

            // 從自訂欄拖回左邊 = 移出自訂欄
            if (autoWidth > 0)
            {
                PanelDrag.Target<GearsetDrag>(origin, origin + new Vector2(autoWidth, height),
                    drag => RemovePin(frame, drag), drag => drag.PinIndex >= 0);
            }
        };

        return layout;
    }

    private static void DrawGearset(PanelFrame frame, GearsetEntry entry, int pinIndex, Vector2 size)
    {
        if (Paint.Item("gearset", entry.Face, size, ItemStyle.IconAndText, Theme.RoleColor(entry.Role)) && !Paint.WasDragged())
            frame.Plugin.Executor.EquipGearset(entry.Index);

        PanelDrag.Source(new GearsetDrag(entry.Name, entry.Job, pinIndex), entry.Name);
    }

    private static GearsetEntry? Find(List<GearsetEntry> gearsets, string name, uint job)
    {
        foreach (var gearset in gearsets)
        {
            if (gearset.Name == name && gearset.Job == job)
                return gearset;
        }

        return null;
    }

    /// <summary>
    /// 對不上任何套裝的釘選（改了名、換了職業、刪掉了）拿掉，那組套裝就回到左邊。
    /// 一組套裝都讀不到時不動（剛登入、還沒載入），免得整欄被清空。
    /// </summary>
    private static void PrunePins(PanelFrame frame, List<GearsetEntry> gearsets)
    {
        if (gearsets.Count == 0) return;

        var pins = frame.Config.GearsetPins;
        var removed = pins.RemoveAll(pin => Find(gearsets, pin.Name, pin.Job) == null);

        // 同一組被釘兩次的也去掉
        var seen = new HashSet<(string, uint)>();
        removed += pins.RemoveAll(pin => !seen.Add((pin.Name, pin.Job)));

        if (removed > 0)
            frame.Plugin.Save();
    }

    private static void InsertPin(PanelFrame frame, GearsetDrag drag, int at)
    {
        var pins = frame.Config.GearsetPins;

        var existing = pins.FindIndex(p => p.Name == drag.Name && p.Job == drag.Job);
        if (existing >= 0)
        {
            pins.RemoveAt(existing);
            if (existing < at) at--;
        }

        pins.Insert(Math.Clamp(at, 0, pins.Count), new GearsetPin { Name = drag.Name, Job = drag.Job });
        frame.Plugin.Save();
    }

    private static void RemovePin(PanelFrame frame, GearsetDrag drag)
    {
        if (frame.Config.GearsetPins.RemoveAll(p => p.Name == drag.Name && p.Job == drag.Job) > 0)
            frame.Plugin.Save();
    }

    /// <summary>跟遊戲職業頁的分類名稱一致。</summary>
    private static string RoleName(JobRole role) => role switch
    {
        JobRole.Tank => "防護職業",
        JobRole.Healer => "治療職業",
        JobRole.Melee => "近戰職業",
        JobRole.PhysicalRanged => "遠程物理職業",
        JobRole.MagicalRanged => "遠程魔法職業",
        JobRole.Crafter => "能工巧匠",
        _ => "大地使者"
    };
}
