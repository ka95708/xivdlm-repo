using System;
using System.Collections.Generic;
using System.Threading;

namespace AetherKit.Game.Workshop;

/// <summary>
/// 整週排班的局部改良（AetherKit 新增，原版沒有）。
/// <para>
/// Mild 是貪婪法：每天只取當下的最佳解，之後不再回頭。這裡從 Mild 的結果出發，
/// 一次只換一天：在其他天固定的情況下，用「前幾天的實際產量與幹勁」重新求出這天的前幾名候選，
/// 每個候選都以整週模擬（<see cref="WeekSim"/>）的總收益評分，有變好才採用；
/// 也會嘗試把休息日換到別天。重複到整輪都沒有改進為止，所以結果只會比輸入好或一樣。
/// </para>
/// </summary>
public static class WeekRefiner
{
    /// <summary>預設最多改良幾輪（每輪把每一天都試過一次）。</summary>
    public const int DefaultMaxRounds = 8;

    /// <summary>改良「每天同一種佇列」的整週排班。回傳模擬後的整週結果（null = 休息）。</summary>
    public static Batch?[] RefineSingle(SolverCtx ctx, DemandPattern[] pat, Batch?[] week, CancellationToken token = default, int maxRounds = DefaultMaxRounds)
    {
        var solver = new SimplifySolver();
        return Refine(pat, week, token, maxRounds,
            w =>
            {
                var (sim, val, cost) = WeekSim.Single(ctx, pat, w, 0, 0);
                return (sim, Cmp(ctx, val, cost));
            },
            (w, day) =>
            {
                WeekSim.Single(ctx, pat, w, 0, day, 0, out var sub, out var tension);
                return (sub, tension);
            },
            (demand, tension) => solver.Solve(DayCtx(ctx, tension), demand, 0));
    }

    /// <summary>改良「每天至多兩種佇列」的整週排班。回傳模擬後的整週結果（null = 休息）。</summary>
    public static Batches?[] RefineDual(SolverCtx ctx, DemandPattern[] pat, Batches?[] week, CancellationToken token = default, int maxRounds = DefaultMaxRounds)
    {
        var solver = new AdvancedSimplifySolver<BFSolver>(new BFSolver());
        var workers = ctx.Info.Workers;
        return Refine(pat, week, token, maxRounds,
            w =>
            {
                var (sim, val, cost) = WeekSim.Dual(ctx, pat, w, 0, 0);
                return (sim, Cmp(ctx, val, cost));
            },
            (w, day) =>
            {
                WeekSim.Dual(ctx, pat, w, 0, day, 0, out var sub, out var tension);
                return (sub, tension);
            },
            (demand, tension) => solver.Solve(DayCtx(ctx, tension), demand, workers));
    }

    private static T?[] Refine<T>(
        DemandPattern[] pat,
        T?[] week,
        CancellationToken token,
        int maxRounds,
        Func<T?[], (T?[] Sim, ushort Cmp)> eval,
        Func<T?[], int, (sbyte[] Sub, byte Tension)> prefix,
        Func<sbyte[], byte, T[]> candidates)
        where T : struct
    {
        var (bestSim, bestVal) = eval(week);
        var cur = (T?[])week.Clone();
        var days = cur.Length;

        // 同一天在相同（幹勁, 需求）下的候選不會變，跨輪重複使用
        var cache = new Dictionary<(int Day, ulong Key), T[]>();

        for (var round = 0; round < maxRounds; round++)
        {
            var improved = false;
            for (var target = 0; target < days; target++)
            {
                token.ThrowIfCancellationRequested();

                // 要重新求解的底稿：這天有排班就只清掉這天；這天休息就輪流把其他工作日改成休息
                var bases = new List<T?[]>();
                if (cur[target].HasValue)
                {
                    var b = (T?[])cur.Clone();
                    b[target] = null;
                    bases.Add(b);
                }
                else
                {
                    for (var w = 0; w < days; w++)
                    {
                        if (!cur[w].HasValue)
                            continue;
                        var b = (T?[])cur.Clone();
                        b[w] = null;
                        bases.Add(b);
                    }
                }

                T?[]? bestWeek = null;
                foreach (var b in bases)
                {
                    var (sub, tension) = prefix(b, target);
                    var demand = Prediction.GetDemands(pat, (byte)(target + 1));
                    var n = Math.Min(demand.Length, sub.Length);
                    for (var k = 0; k < n; k++)
                        demand[k] = (sbyte)(demand[k] - sub[k]);

                    var key = (target, Hash(tension, demand));
                    if (!cache.TryGetValue(key, out var cands))
                    {
                        cands = candidates(demand, tension);
                        cache[key] = cands;
                    }

                    foreach (var c in cands)
                    {
                        var trial = (T?[])b.Clone();
                        trial[target] = c;
                        var (sim, val) = eval(trial);
                        if (val > bestVal)
                        {
                            bestVal = val;
                            bestSim = sim;
                            bestWeek = trial;
                        }
                    }
                }

                if (bestWeek != null)
                {
                    cur = bestWeek;
                    improved = true;
                }
            }

            if (!improved)
                break;
        }

        return bestSim;
    }

    /// <summary>（幹勁, 需求）的 FNV 雜湊，作為候選快取的鍵。</summary>
    private static ulong Hash(byte tension, sbyte[] demand)
    {
        unchecked
        {
            var hash = (0xcbf29ce484222325UL ^ tension) * 0x100000001b3UL;
            foreach (var d in demand)
                hash = (hash ^ (ulong)(long)d) * 0x100000001b3UL;
            return hash;
        }
    }

    private static ushort Cmp(SolverCtx ctx, ushort val, ushort cost)
        => ctx.Limit.WithCost ? (ushort)(val - cost) : val;

    /// <summary>單日求解用的上下文：幹勁設成這天開工時的值。</summary>
    private static SolverCtx DayCtx(SolverCtx ctx, byte tension)
    {
        var info = ctx.Info;
        info.Tension = tension;
        return new SolverCtx(ctx.Repo, info, ctx.Limit);
    }
}

/// <summary>在整週求解器的結果上再做 <see cref="WeekRefiner.RefineSingle"/>。</summary>
public sealed class RefinedGSolver<G> : IGSolver
    where G : IGSolver
{
    private readonly G inner;

    /// <summary>包裝整週求解器。</summary>
    public RefinedGSolver(G inner)
    {
        this.inner = inner;
    }

    /// <inheritdoc/>
    public Batch?[] Solve(SolverCtx ctx, DemandPattern[] pat)
        => WeekRefiner.RefineSingle(ctx, pat, inner.Solve(ctx, pat));
}
