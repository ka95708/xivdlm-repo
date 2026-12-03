using System;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherKit.Core;
using CsGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AetherKit.Tweaks;

/// <summary>
/// 仙人微彩：彩票視窗一打開就自動玩完。照期望值最高的策略翻 3 格、選線、確認、離開。
/// 設定開著時，玩完再跟同一個 NPC 買下一張，直到今天的次數用完（NPC 不再問要不要買）。
///
/// 操作都是送彩票視窗自己的 callback：翻格 (1, 格子)、選線 (2, 線)、離開 (-1)。
/// 第一次算最佳解大約要零點幾秒，放到背景算，算完下一幀再按，不會卡畫面。
/// </summary>
public sealed unsafe class MiniCactpot : Tweak
{
    private const string Addon = "LotteryDaily";

    private static readonly TimeSpan StepDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan ConfirmExitWindow = TimeSpan.FromSeconds(3);

    /// <summary>離開後等多久再找 NPC 買下一張（等離開的確認框、對話結束）。</summary>
    private static readonly TimeSpan NextTicketDelay = TimeSpan.FromSeconds(3.5);

    /// <summary>找 NPC 之後，等多久還沒出現購買確認或彩票視窗就當作今天玩完了。</summary>
    private static readonly TimeSpan BuyTimeout = TimeSpan.FromSeconds(8);

    private const float BrokerRange = 6f;

    private DateTime nextStep;
    private DateTime confirmExitUntil;
    private Task<int>? thinking;
    private string thinkingFor = string.Empty;

    /// <summary>賣彩票的 NPC（打開彩票視窗時選著的目標）。</summary>
    private ulong brokerId;

    /// <summary>要找 NPC 買下一張的時間；MinValue = 沒有要買。</summary>
    private DateTime buyAt = DateTime.MinValue;

    /// <summary>找了 NPC、等購買確認或彩票視窗出現的期限；MinValue = 沒在等。</summary>
    private DateTime buyUntil = DateTime.MinValue;

    private int played;
    private Lease? talk;

    public override string Id => "mini-cactpot";
    public override string Name => "仙人微彩";
    public override string Description => "打開仙人微彩就自動玩：照期望值最高的策略翻格、選線、確認、離開。可以設定玩完自動再買，玩完今天剩下的次數。";
    public override TweakGroup Group => TweakGroup.GoldSaucer;
    public override TweakKind Kind => TweakKind.Auto;
    public override string Where => "金碟遊樂場的仙人微彩視窗";
    public override bool HasSettings => true;

    protected override void OnDisable()
    {
        thinking = null;
        confirmExitUntil = DateTime.MinValue;
        StopContinue();
    }

    public override void DrawSettings()
    {
        var keepGoing = Config.MiniCactpotContinue;
        if (ImGui.Checkbox("玩完自動再買下一張，玩完今天剩下的次數", ref keepGoing))
        {
            Config.MiniCactpotContinue = keepGoing;
            Save();
        }

        ImGui.TextDisabled("跟賣彩票的 NPC 打開一次就好，之後會自己再找同一個 NPC 買。走開（6 米外）或按住暫停鍵就停。");
    }

    public override void Update(DateTime now)
    {
        // 離開後遊戲會再問一次，短時間內按「是」
        if (now < confirmExitUntil)
        {
            var yesno = Addons.Get("SelectYesno");
            if (yesno != null && Addons.ClickYes(yesno)) confirmExitUntil = DateTime.MinValue;
        }

        if (now < nextStep) return;

        var unit = Addons.Get(Addon);
        if (unit == null)
        {
            thinking = null;
            Continue(now);
            return;
        }

        // 彩票視窗開著：記下賣彩票的 NPC（對話時選著的目標），買下一張時找同一個
        if (Services.Targets.Target is { ObjectKind: ObjectKind.EventNpc } npc) brokerId = npc.GameObjectId;
        buyUntil = DateTime.MinValue;

        var addon = (AddonLotteryDaily*)unit;
        var board = new int[9];
        var revealed = 0;
        for (var i = 0; i < 9; i++)
        {
            board[i] = addon->GameNumbers[i];
            if (board[i] != 0) revealed++;
        }

        // 選完線，全部數字都翻開了：結算完畢，離開
        if (revealed == 9)
        {
            Addons.Fire(unit, -1);
            unit->Close(true);
            confirmExitUntil = now + ConfirmExitWindow;
            nextStep = now + StepDelay;
            played++;

            if (Config.MiniCactpotContinue && brokerId != 0)
            {
                buyAt = now + NextTicketDelay;
                talk ??= Core.Talk.Acquire(Owner);
            }

            return;
        }

        if (revealed >= CactpotSolver.RevealedBeforeLine)
        {
            var (line, expected) = CactpotSolver.BestLine(board);
            // [改記憶體] 視窗上選中的線（見 改版檢查清單.md）
            addon->UnkNumber3D4 = line;
            Addons.Fire(unit, 2, line);
            Notify.Info("仙人微彩", $"選第 {line + 1} 條線，期望約 {expected:0} MGP。");
            Log.Write($"盤面 {string.Join(",", board)} 選第 {line + 1} 條線，期望 {expected:0}");
            nextStep = now + StepDelay;
            return;
        }

        Reveal(unit, board, now);
    }

    /// <summary>玩完一張後：找同一個 NPC 再買一張；NPC 不再問要不要買，就是今天的次數用完了。</summary>
    private void Continue(DateTime now)
    {
        if (buyAt == DateTime.MinValue) return;

        if (Core.Paused)
        {
            Log.Write("按住暫停鍵，不再自動買下一張");
            StopContinue();
            return;
        }

        // 等著買：購買確認框出現就按「是」
        if (buyUntil != DateTime.MinValue)
        {
            var yesno = Addons.Get("SelectYesno");
            if (yesno != null)
            {
                Log.Write($"買下一張：{Addons.YesnoPrompt(yesno)}");
                Addons.ClickYes(yesno);
                buyUntil = now + BuyTimeout;
                nextStep = now + StepDelay;
                return;
            }

            if (now < buyUntil) return;

            Log.Write($"找 NPC 後沒出現購買確認，今天應該玩完了（這次玩了 {played} 張）");
            Notify.Info("仙人微彩", $"今天的仙人微彩玩完了（這次自動玩了 {played} 張）。");
            StopContinue();
            return;
        }

        if (now < buyAt || now < confirmExitUntil) return;
        if (Services.Condition[ConditionFlag.OccupiedInEvent] || Services.Condition[ConditionFlag.OccupiedInQuestEvent]) return;

        var broker = Services.Objects.SearchById(brokerId);
        var player = Services.Objects.LocalPlayer;
        if (broker == null || player == null || System.Numerics.Vector3.Distance(broker.Position, player.Position) > BrokerRange)
        {
            Log.Write("離賣彩票的 NPC 太遠，不再自動買下一張");
            StopContinue();
            return;
        }

        Services.Targets.Target = broker;
        // [遊戲函式] 跟 NPC 對話（見 改版檢查清單.md）
        TargetSystem.Instance()->InteractWithObject((CsGameObject*)broker.Address);
        Log.Write($"玩完第 {played} 張，找 {broker.Name} 買下一張");
        buyUntil = now + BuyTimeout;
    }

    private void StopContinue()
    {
        buyAt = DateTime.MinValue;
        buyUntil = DateTime.MinValue;
        played = 0;
        talk?.Dispose();
        talk = null;
    }

    /// <summary>背景算下一格該翻哪格，算完（而且盤面沒變）才按。</summary>
    private void Reveal(AtkUnitBase* unit, int[] board, DateTime now)
    {
        var key = string.Join(",", board);

        if (thinking == null || thinkingFor != key)
        {
            var copy = (int[])board.Clone();
            thinking = Task.Run(() => CactpotSolver.BestCell(copy));
            thinkingFor = key;
            return;
        }

        if (!thinking.IsCompleted) return;

        var cell = thinking.Result;
        thinking = null;
        if (cell < 0) return;

        Log.Write($"盤面 {string.Join(",", board)} 翻第 {cell} 格");
        Addons.Fire(unit, 1, (uint)cell);
        nextStep = now + StepDelay;
    }
}
