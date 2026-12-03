using System;
using AetherKit.Core;

namespace AetherKit.Tweaks;

/// <summary>
/// 交出道具時自動繳交（Daily Routines 的「自動提交物品」）：NPC 的「交出道具」視窗（Request）一出現，
/// 借用核心能力「交道具」把道具放進去並按「交出」，視窗關掉就歸還。
/// 實際操作都在 <see cref="RequestHandin"/>，跟自動流程用的是同一份。
/// </summary>
public sealed class AutoRequestHandin : Tweak
{
    private const string Addon = "Request";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(100);

    private DateTime nextCheck;
    private Lease? lease;

    public override string Id => "auto-request-handin";
    public override string Name => "自動交出道具";
    public override string Description => "NPC 要你交道具時（交出道具視窗），自動把道具放進去並按「交出」。按住暫停鍵可以自己處理。";
    public override TweakGroup Group => TweakGroup.Items;
    public override TweakKind Kind => TweakKind.Auto;
    public override string? Where => "交出道具視窗";

    public override void Update(DateTime now)
    {
        if (now < nextCheck) return;
        nextCheck = now + CheckInterval;

        var open = Addons.IsOpen(Addon);
        if (open && lease == null)
        {
            // 只在視窗開著時借用：借用期間 TextAdvance 會暫停，平常不要一直借著
            lease = Core.Handin.Acquire(Owner);
            Log.Write("交出道具視窗出現，開始自動交出");
        }
        else if (!open && lease != null)
        {
            Release();
            Log.Write("交出道具視窗關閉");
        }
    }

    protected override void OnDisable() => Release();

    private void Release()
    {
        lease?.Dispose();
        lease = null;
    }
}
