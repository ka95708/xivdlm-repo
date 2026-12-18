using System;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;

namespace AetherKit.Tweaks;

/// <summary>
/// 固定喊話頻道：遊戲在聊天輸入框離開焦點（發言或點別處）時，會把喊話頻道切回上一個頻道；
/// 這個小功能在那一刻把頻道切回喊話。
///
/// 「被遊戲切回去」要同時符合：
/// - 跟輸入框離開焦點在同一幀或只差一兩幀（遊戲是離開焦點時順便切的，自己換頻道不會剛好同一幀）；
/// - 切到的是進喊話之前的那個頻道（遊戲切回「上一個頻道」）。
/// 所以從喊話換到別的頻道後馬上點別處，不會被切回喊話。
/// 切頻道用遊戲自己切換頻道的函式，跟在聊天欄選頻道一樣。
/// </summary>
public sealed unsafe class StickyShout : Tweak
{
    /// <summary>RaptureShellModule.ChatType 的喊話（log 確認過：切到喊話時是 5）。</summary>
    private const int ShoutChannel = 5;

    /// <summary>頻道改變和輸入框離開焦點最多差幾幀，才算遊戲切回去的。</summary>
    private const long MaxFrameGap = 2;

    private long frame;
    private int lastChannel = -1;

    /// <summary>進喊話之前的頻道（遊戲會切回這個）。</summary>
    private int beforeShout = -1;

    private bool lastInputActive;
    private long blurFrame = long.MinValue / 2;

    /// <summary>剛離開喊話、等著看是不是跟離開焦點同時發生：離開的幀和切到的頻道。</summary>
    private long leftShoutFrame = long.MinValue / 2;
    private int leftShoutTo = -1;

    public override string Id => "sticky-shout";
    public override string Name => "固定喊話頻道";
    public override string Description => "切到喊話頻道後，發言或點別處都不會被切回上一個頻道。";
    public override TweakGroup Group => TweakGroup.Interface;
    public override TweakKind Kind => TweakKind.Auto;
    public override string Where => "聊天欄的頻道";

    protected override void OnEnable()
    {
        lastChannel = -1;
        beforeShout = -1;
        leftShoutTo = -1;
    }

    public override void Update(DateTime now)
    {
        var shell = Shell();
        var atk = RaptureAtkModule.Instance();
        if (shell == null || atk == null) return;

        frame++;

        var inputActive = atk->AtkModule.IsTextInputActive();
        if (lastInputActive && !inputActive) blurFrame = frame;
        lastInputActive = inputActive;

        var channel = shell->ChatType;
        if (channel != lastChannel)
        {
            var previous = lastChannel;
            lastChannel = channel;
            Log.Write($"頻道 {previous} → {channel}（輸入中 {inputActive}）");

            if (channel == ShoutChannel && previous != ShoutChannel) beforeShout = previous;

            if (previous == ShoutChannel)
            {
                leftShoutFrame = frame;
                leftShoutTo = channel;
            }
        }

        if (leftShoutTo < 0 || channel == ShoutChannel) return;

        // 離開焦點可能在頻道改變的前後一兩幀才偵測到，等一下再判斷
        if (frame - leftShoutFrame <= MaxFrameGap && Math.Abs(blurFrame - leftShoutFrame) > MaxFrameGap) return;

        var target = leftShoutTo;
        leftShoutTo = -1;

        var withBlur = Math.Abs(blurFrame - leftShoutFrame) <= MaxFrameGap;
        if (!withBlur || target != beforeShout || channel != target)
        {
            Log.Write($"自己換頻道（離開焦點 {withBlur}，切到 {target}，進喊話前 {beforeShout}），不切回");
            return;
        }

        // [遊戲函式] 切換聊天頻道（同在聊天欄選頻道）
        shell->ChangeChatChannel(ShoutChannel, 0, null, true);
        lastChannel = shell->ChatType;
        Log.Write($"輸入框離開焦點時被切回頻道 {target}，切回喊話（現在 {lastChannel}）");
    }

    private static RaptureShellModule* Shell()
    {
        var ui = UIModule.Instance();
        return ui == null ? null : ui->GetRaptureShellModule();
    }
}
