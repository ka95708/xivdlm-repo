using System;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherKit.Core;

namespace AetherKit.Tweaks;

/// <summary>
/// 連續鑑定：優雷卡的文理碑文、上鎖的寶箱等「道具鑑定」一次只能鑑定一個，
/// 每次都要在「道具鑑定結果」按「繼續鑑定」。這裡在結果視窗上加「連續鑑定」按鈕，
/// 按下後一直幫忙按「繼續鑑定」，中間問「確定要鑑定…嗎？」就按「是」，直到按鈕變灰（沒有可鑑定的了）。
///
/// 流程：結果視窗（ItemInspectionResult）按「繼續鑑定」（按鈕節點 74）→（可能有確認框）→ 結果視窗再出現 → 再按。
/// 按了之後結果視窗會先關掉再出現；萬一沒關、直接換內容，等一下也算鑑定了一個。
/// 每幀檢查，結果一出現、按鈕能按就馬上按；執行中停止按鈕留在原地，不跟著視窗閃。
/// </summary>
public sealed unsafe class AutoAppraise : Tweak
{
    private const string ResultAddon = "ItemInspectionResult";

    // ItemInspectionResult 的「繼續鑑定」按鈕（Addon 11009）
    private const uint NextButtonNode = 74;

    // 「確定要鑑定<道具>嗎？ 還可以鑑定<n>次。（持有數量：<n>）」，只比對道具名前面那段
    private const uint ConfirmRow = 11005;

    // 按了之後至少隔這麼久才看下一步，免得同一幀重複按
    private static readonly TimeSpan AfterClick = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan SameWindowAfter = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan ResultTimeout = TimeSpan.FromSeconds(10);

    // 「繼續鑑定」灰掉超過這麼久才算鑑定完（剛出現的結果視窗按鈕可能還沒好）
    private static readonly TimeSpan DisabledFor = TimeSpan.FromSeconds(1);

    private static string? confirmHead;

    private bool running;
    private int done;
    private DateTime nextStep;
    private DateTime? sentAt;
    private bool resultClosed;
    private DateTime? disabledSince;

    public override string Id => "auto-appraise";
    public override string Name => "連續鑑定";
    public override string Description => "道具鑑定結果加「連續鑑定」按鈕，自動一直按「繼續鑑定」，直到沒有可鑑定的道具（優雷卡文理碑文、上鎖的寶箱等）。";
    public override TweakGroup Group => TweakGroup.Items;
    public override TweakKind Kind => TweakKind.Button;
    public override string Where => "道具鑑定結果視窗上方（先手動鑑定一個）";

    protected override void OnDisable() => Finish(null);

    public override void AddButtons(AddonBar bar)
    {
        if (running)
        {
            // 每鑑定一個結果視窗都會關掉再開，停止按鈕留在原地才按得到
            bar.Button(ResultAddon, $"停止（已鑑定 {done} 個）", () => Finish("已停止"));
            bar.Keep(ResultAddon);
        }
        else
        {
            bar.Button(ResultAddon, "連續鑑定", Start, tooltip: Description);
        }
    }

    private void Start()
    {
        if (running || !Addons.IsOpen(ResultAddon)) return;

        if (!Core.Lock.TryAcquire(Owner, Name, () => Finish("已停止")))
        {
            Notify.Error(Name, $"{Core.Lock.Label} 正在執行，先停止它。");
            return;
        }

        Log.Write("開始");
        running = true;
        done = 0;
        sentAt = null;
        disabledSince = null;
        nextStep = DateTime.MinValue;
    }

    public override void Update(DateTime now)
    {
        if (!running || now < nextStep) return;

        if (Step(now) is { } message)
            Finish(message);
    }

    private string? Step(DateTime now)
    {
        var result = Addons.Get(ResultAddon);

        // 按了「繼續鑑定」，等確認框和下一個結果（每幀看一次，一出現就接著按）
        if (sentAt is { } sent)
        {
            var yesno = Addons.Get("SelectYesno");
            if (yesno != null && IsAppraiseConfirm(yesno))
            {
                Log.Write($"確認：{Addons.YesnoPrompt(yesno)}");
                Addons.ClickYes(yesno);
                nextStep = now + AfterClick;
                return null;
            }

            if (result == null)
            {
                resultClosed = true;
                return now - sent > ResultTimeout ? $"沒有出現鑑定結果，停止（已鑑定 {done} 個）" : null;
            }

            // 結果視窗關掉又出現，或一直開著但已經過了一陣子（直接換內容）
            if (!resultClosed && now - sent < SameWindowAfter) return null;

            done++;
            sentAt = null;
            disabledSince = null;
        }

        if (result == null) return $"鑑定結果視窗關掉了，停止（已鑑定 {done} 個）";

        var button = NextButton(result);
        if (button == null || !button->AtkResNode->IsVisible()) return null; // 還沒準備好，下一幀再看

        if (!button->IsEnabled)
        {
            disabledSince ??= now;
            return now - disabledSince.Value >= DisabledFor ? $"鑑定完成，共 {done} 個" : null;
        }

        if (!Addons.ClickButton(result, button)) return null;

        Log.Write($"按繼續鑑定（已鑑定 {done} 個）");
        sentAt = now;
        resultClosed = false;
        disabledSince = null;
        nextStep = now + AfterClick;
        return null;
    }

    private static AtkComponentButton* NextButton(AtkUnitBase* result)
    {
        var node = result->GetNodeById(NextButtonNode);
        return node == null ? null : node->GetAsAtkComponentButton();
    }

    private static bool IsAppraiseConfirm(AtkUnitBase* yesno)
    {
        if (confirmHead == null)
        {
            var template = Addons.Text(ConfirmRow);
            var cut = template.IndexOf('嗎');
            confirmHead = (cut > 0 ? template[..cut] : template).Trim();
        }

        return confirmHead.Length > 0 && Addons.YesnoPrompt(yesno).StartsWith(confirmHead, StringComparison.Ordinal);
    }

    private void Finish(string? message)
    {
        if (!running) return;

        running = false;
        sentAt = null;
        Core.Lock.Release(Owner);
        Log.Write($"結束：{message ?? "小功能被關閉"}（鑑定 {done} 個）");
        if (message != null) Notify.Info(Name, message);
    }
}
