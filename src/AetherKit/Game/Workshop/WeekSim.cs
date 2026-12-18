// Ported from mji-craftwork (https://github.com/ffxiv-cyou/ffxiv-island-sanctuary-craftwork), Apache License 2.0. Copyright (c) Jim Jiang and contributors.
using System;

namespace AetherKit.Game.Workshop;

/// <summary>
/// 整週模擬（原為 MildSolver / MildMultiSolver 各自的 calc_value）。
/// 依天數順序模擬：前幾天的產量會扣減之後的需求，幹勁也一路累積到之後的天數。
/// </summary>
internal static class WeekSim
{
    /// <summary>模擬第 begin 天到結尾（每天同一種佇列），回傳模擬後的整週結果與總收益、總成本。</summary>
    public static (Batch?[] Result, ushort Value, ushort Cost) Single(SolverCtx ctx, DemandPattern[] pat, Batch?[] current, int begin, byte tension)
        => Single(ctx, pat, current, begin, current.Length, tension, out _, out _);

    /// <summary>
    /// 模擬第 begin 天到第 end 天之前（每天同一種佇列）。
    /// demandSub：模擬範圍內的產量（之後的需求要扣掉的量）；endTension：第 end 天開工時的幹勁。
    /// </summary>
    public static (Batch?[] Result, ushort Value, ushort Cost) Single(SolverCtx ctx, DemandPattern[] pat, Batch?[] current, int begin, int end, byte tension, out sbyte[] demandSub, out byte endTension)
    {
        var result = new Batch?[current.Length];
        var info = ctx.Info;
        info.Tension = tension;
        ushort val = 0;
        ushort cost = 0;

        demandSub = new sbyte[pat.Length];
        Span<RecipeState> recipe = stackalloc RecipeState[6];

        for (var i = begin; i < end; i++)
        {
            var cur = current[i];
            if (!cur.HasValue)
            {
                result[i] = null;
                continue;
            }

            var batch = cur.Value;
            // 需求變動
            var demand = Prediction.GetDemands(pat, (byte)(i + 1));
            for (var k = 0; k < batch.Seq; k++)
            {
                int id = batch.Steps[k];
                recipe[k] = ctx.Repo.State(id, (sbyte)(demand[id] - demandSub[id]));
            }

            Batch nb;
            (nb, info) = Simulator.SimulateBatchSeq(info, recipe[..batch.Seq]);

            // 更新需求變動表
            for (var k = 0; k < nb.Seq; k++)
            {
                int id = nb.Steps[k];
                var produce = (sbyte)((k == 0 ? 1 : 2) * (sbyte)ctx.Info.Workers);
                demandSub[id] = (sbyte)(demandSub[id] + produce);
            }
            result[i] = nb;
            val = (ushort)(val + nb.Value);
            cost = (ushort)(cost + nb.Cost);
        }

        endTension = info.Tension;
        return (result, val, cost);
    }

    /// <summary>模擬第 begin 天到結尾（每天至多兩種佇列），回傳模擬後的整週結果與總收益、總成本。</summary>
    public static (Batches?[] Result, ushort Value, ushort Cost) Dual(SolverCtx ctx, DemandPattern[] pat, Batches?[] current, int begin, byte tension)
        => Dual(ctx, pat, current, begin, current.Length, tension, out _, out _);

    /// <summary>同 <see cref="Single(SolverCtx, DemandPattern[], Batch?[], int, int, byte, out sbyte[], out byte)"/>，但每天至多兩種佇列。</summary>
    public static (Batches?[] Result, ushort Value, ushort Cost) Dual(SolverCtx ctx, DemandPattern[] pat, Batches?[] current, int begin, int end, byte tension, out sbyte[] demandSub, out byte endTension)
    {
        var result = new Batches?[current.Length];
        var info = ctx.Info;
        info.Tension = tension;
        ushort val = 0;
        ushort cost = 0;

        demandSub = new sbyte[pat.Length];
        var recipes = new WorkerQueue[2];
        var output = new WorkerBatch[2];

        for (var i = begin; i < end; i++)
        {
            var cur = current[i];
            if (!cur.HasValue)
            {
                result[i] = null;
                continue;
            }

            var batch = cur.Value;
            // 需求變動
            var demand = Prediction.GetDemands(pat, (byte)(i + 1));
            for (var q = 0; q < 2; q++)
            {
                var wb = batch.Get(q);
                var recipe = new RecipeQueue();
                for (var k = 0; k < wb.Batch.Seq; k++)
                {
                    int id = wb.Batch.Steps[k];
                    recipe[k] = ctx.Repo.State(id, (sbyte)(demand[id] - demandSub[id]));
                }
                recipes[q] = new WorkerQueue(wb.Workers, recipe);
            }

            info = Simulator.SimulateMultiBatch(info, recipes, output);

            // 更新需求變動表
            foreach (var wb in output)
                wb.Batch.DemandSub(demandSub, (sbyte)wb.Workers);

            batch.SetResult(output);

            result[i] = batch;
            val = (ushort)(val + batch.Value);
            cost = (ushort)(cost + batch.Cost);
        }

        endTension = info.Tension;
        return (result, val, cost);
    }
}
