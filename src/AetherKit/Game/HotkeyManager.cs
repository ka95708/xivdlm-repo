using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AetherKit.UI;
using Dalamud.Game.ClientState.Keys;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace AetherKit.Game;

/// <summary>
/// 工具列的快捷鍵：寫在 ToolbarLayout 裡的開關，按下等於點一下。
///
/// 偵測走 Win32 GetKeyboardState，攔截走 Dalamud 的 IKeyState，兩邊刻意分開：
/// IKeyState 是遊戲自己的按鍵陣列，攔截時會往裡面寫 false — 如果連偵測也讀它，等於自己把自己消音。
/// 在遊戲執行緒（Framework.Update）跑。
/// </summary>
public sealed unsafe class HotkeyManager
{
    private const int KeyCount = 256;

    // 修飾鍵的虛擬鍵碼。GetKeyboardState 的這幾格已經把左右鍵合併好了。
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    private readonly byte[] keyboard = new byte[KeyCount];
    private readonly List<SwitchCell> cells;
    private readonly HashSet<SwitchCell> firing = new();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKeyboardState(byte[] lpKeyState);

    public HotkeyManager(IEnumerable<SwitchCell> cells) => this.cells = cells.ToList();

    /// <summary>
    /// 繪製執行緒每幀寫進來的快照。ImGui 的狀態只能在它自己的執行緒上問，
    /// 所以先存起來給遊戲執行緒讀。
    /// </summary>
    public volatile bool ImGuiWantsKeyboard;

    public void Update()
    {
        if (!GetKeyboardState(keyboard)) return;

        var ctrl = IsDown(VkControl);
        var alt = IsDown(VkMenu);
        var shift = IsDown(VkShift);
        var typing = IsTyping();

        foreach (var cell in cells)
        {
            var hotkey = cell.Hotkey!;
            var match = !typing && IsDown(hotkey.Key) && ctrl == hotkey.Ctrl && alt == hotkey.Alt && shift == hotkey.Shift;

            if (!match)
            {
                firing.Remove(cell);
                continue;
            }

            if (hotkey.BlocksGame)
                BlockGameKey(hotkey.Key);

            // 只在按下的那一刻觸發一次，按住不連發
            if (firing.Add(cell))
                cell.Toggle();
        }
    }

    public void Reset() => firing.Clear();

    private bool IsDown(int vk) => vk is > 0 and < KeyCount && (keyboard[vk] & 0x80) != 0;

    /// <summary>把遊戲看到的按鍵狀態清掉。只能寫 0，而且冷門鍵不在有效清單裡。</summary>
    private static void BlockGameKey(int vk)
    {
        if (!Services.KeyState.IsVirtualKeyValid(vk)) return;

        try
        {
            Services.KeyState[vk] = false;
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, $"攔截按鍵失敗: {vk}");
        }
    }

    /// <summary>插件的輸入框、或遊戲自己的聊天欄有焦點時不要觸發。</summary>
    private bool IsTyping()
    {
        if (ImGuiWantsKeyboard) return true;

        var atk = RaptureAtkModule.Instance();
        return atk != null && atk->IsTextInputActive();
    }

    public static string Describe(Hotkey hotkey)
    {
        if (!hotkey.IsSet) return "（未設定）";

        var text = string.Empty;
        if (hotkey.Ctrl) text += "Ctrl + ";
        if (hotkey.Alt) text += "Alt + ";
        if (hotkey.Shift) text += "Shift + ";

        return text + ((VirtualKey)hotkey.Key).GetFancyName();
    }
}
