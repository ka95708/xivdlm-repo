// Ported from ffxiv-island-workshop-tw (https://github.com/cxzzsf0896753245657-hue/ffxiv-island-workshop-tw),
// a modified mji-craftwork (https://github.com/ffxiv-cyou/ffxiv-island-sanctuary-craftwork), Apache License 2.0.
using System;
using System.Collections.Generic;

namespace AetherKit.Game.Workshop;

/// <summary>
/// 暴力搜尋的剪枝加速（結果與完整列舉完全一致）。
/// <para>
/// 對任一部分序列，用「剩餘時數 × 最高可能單價」的背包上界估計其子樹的最大收益；
/// 上界不可能勝過目前最佳（或達不到候選門檻）時，整棵子樹略過。
/// 上界忽略主題連擊與重複限制，也假設需求沒被自身產量扣減，所以一定 ≥ 真實值。
/// </para>
/// </summary>
public sealed partial class BFSolver
{
    /// <summary>
    /// 上界表：ub[t, rem] = 從幹勁 t 開始、剩 rem 小時時，後續步驟（都當作連擊 ×2）收益的上界。
    /// </summary>
    internal static uint[,] UpperBoundTable(SolverCtx ctx, sbyte[] demands, byte workers)
    {
        int cap = ctx.Info.MaxTension;
        var ub = new uint[cap + 1, 25];
        var maxTime = Math.Min((int)ctx.Limit.Time, 24);

        // 預先算出各配方在各幹勁下的單步價值（需求扣減 = 0，為上界）
        var times = new List<int>();
        var values = new List<uint[]>();
        var repo = ctx.Repo;
        for (var k = 0; k < repo.RecipeLen; k++)
        {
            ref readonly var r = ref repo.Recipe(k);
            if (r.CraftTime == 0 || !ctx.Limit.Check(r))
                continue;
            var s = repo.State(r.Id, demands[r.Id]);
            var vals = new uint[cap + 1];
            for (var t = 0; t <= cap; t++)
            {
                var info = ctx.Info;
                info.Tension = (byte)t;
                vals[t] = (uint)Simulator.Simulate(info, s, 0) * 2;
            }
            times.Add(r.CraftTime);
            values.Add(vals);
        }

        for (var rem = 1; rem <= maxTime; rem++)
        {
            for (var t = 0; t <= cap; t++)
            {
                var nt = Math.Min(t + workers, cap);
                uint best = 0;
                for (var x = 0; x < times.Count; x++)
                {
                    var time = times[x];
                    if (time <= rem)
                        best = Math.Max(best, values[x][t] + ub[nt, rem - time]);
                }
                ub[t, rem] = best;
            }
        }
        return ub;
    }

    /// <summary>與 SolveSub 相同的列舉順序，但進入子樹前先以 prune(上界) 判斷要不要略過。</summary>
    private static void SolveSubPruned(SolverCtx ctx, sbyte[] demands, Batch current, CraftworkInfo info, uint[,] ub, Func<uint, bool> prune, BatchCallback cb)
    {
        var repo = ctx.Repo;
        var lastId = current.Last();
        var firstBatch = lastId == 0;
        ref readonly var last = ref repo.Recipe(lastId);
        var limitTime = ctx.Limit.Time;
        var remain = (byte)(limitTime - current.Time);
        var endTime = (byte)(limitTime - 4);

        if (!firstBatch)
            info = info.Next();
        int cap = ctx.Info.MaxTension;
        var nextT = Math.Min((int)info.Next().Tension, cap);

        var len = repo.RecipeLen;
        for (var k = 0; k < len; k++)
        {
            ref readonly var r = ref repo.Recipe(k);
            if (r.CraftTime == 0 || remain < r.CraftTime)
                continue;
            if (!ctx.Limit.Check(r) || last.Id == r.Id)
                continue;
            if (!SolverUtil.BatchCheck(firstBatch, last, r))
                continue;

            int id = r.Id;
            var s = repo.State(id, demands[id]);
            var demandSub = (byte)(current.GetProduce(s.Id) * info.Workers);
            var val = Simulator.Simulate(info, s, demandSub);
            var next = current.Push(r.Id, val, r.Cost, r.CraftTime);

            if (next.Time > endTime)
            {
                cb(next);
            }
            else
            {
                var rem = limitTime - next.Time;
                var bound = next.Value + ub[nextT, Math.Min(rem, 24)];
                if (prune(bound))
                    continue;
                SolveSubPruned(ctx, demands, next, info, ub, prune, cb);
            }
        }
    }

    private static CraftworkInfo InfoWith(SolverCtx ctx, byte workers)
    {
        var info = ctx.Info;
        if (workers != 0)
            info.Workers = workers;
        return info;
    }

    /// <summary>剪枝版 SolveBest：結果與 <see cref="SolverSingleExtensions.SolveBest"/> 完全相同。</summary>
    public Batch BestFast(SolverCtx ctx, sbyte[] demands, byte workers) => SolveBestPruned(ctx, demands, workers);

    /// <summary>剪枝版列舉：只略過「價值 × maxFactor」必定低於 threshold 的子樹。</summary>
    public void EnumThreshold(SolverCtx ctx, sbyte[] demands, byte workers, ushort threshold, float maxFactor, BatchCallback cb)
        => SolveFnThreshold(ctx, demands, workers, threshold, maxFactor, cb);

    /// <summary>剪枝版 SolveBest（考慮成本時退回完整列舉）。</summary>
    public Batch SolveBestPruned(SolverCtx ctx, sbyte[] demands, byte workers)
    {
        if (ctx.Limit.WithCost)
            return this.SolveBest(ctx, demands, workers);

        var info = InfoWith(ctx, workers);
        var ub = UpperBoundTable(ctx, demands, info.Workers);
        ushort bestVal = 0;
        var best = Batch.New();
        SolveSubPruned(ctx, demands, Batch.New(), info, ub,
            bound => bound <= bestVal,
            (in Batch item) =>
            {
                if (bestVal < item.Value)
                {
                    bestVal = item.Value;
                    best = item;
                }
            });
        return best;
    }

    /// <summary>剪枝版列舉：只略過「價值 × maxFactor」必定低於 threshold 的子樹（考慮成本時不剪枝）。</summary>
    public void SolveFnThreshold(SolverCtx ctx, sbyte[] demands, byte workers, ushort threshold, float maxFactor, BatchCallback cb)
    {
        var info = InfoWith(ctx, workers);
        if (ctx.Limit.WithCost)
        {
            SolveSub(ctx, demands, Batch.New(), info, cb);
            return;
        }
        var ub = UpperBoundTable(ctx, demands, info.Workers);
        SolveSubPruned(ctx, demands, Batch.New(), info, ub,
            bound => (float)bound * maxFactor < (float)threshold - 1f,
            cb);
    }

    /// <summary>
    /// 剪枝版「依步驟數加分」的最佳解：排序值 = 價值（考慮成本時扣成本）+ bonus[Seq-1]。
    /// 結果與 SolveBestFn(v + bonus[b.Seq-1]) 相同（相同列舉順序，同分取先出現者）。
    /// </summary>
    public Batch SolveBestSeqBonus(SolverCtx ctx, sbyte[] demands, byte workers, ushort[] bonus)
    {
        var withCost = ctx.Limit.WithCost;
        var info = InfoWith(ctx, workers);
        var ub = UpperBoundTable(ctx, demands, info.Workers);
        uint maxBonus = 0;
        foreach (var b in bonus)
            maxBonus = Math.Max(maxBonus, b);

        ushort bestVal = 0;
        var best = Batch.New();
        // 上界：目前價值 + 剩餘時數最多還能賺的 + 最大加分（成本只會讓分數更低，仍是上界）
        SolveSubPruned(ctx, demands, Batch.New(), info, ub,
            bound => bound + maxBonus <= bestVal,
            (in Batch item) =>
            {
                var v = withCost ? (ushort)Math.Max(0, item.Value - item.Cost) : item.Value;
                var s = item.Seq;
                v = (ushort)(v + (s >= 1 && s <= 6 ? bonus[s - 1] : 0));
                if (bestVal < v)
                {
                    bestVal = v;
                    best = item;
                }
            });
        return best;
    }
}
