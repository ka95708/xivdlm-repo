// Ported from mji-craftwork (https://github.com/ffxiv-cyou/ffxiv-island-sanctuary-craftwork), Apache License 2.0. Copyright (c) Jim Jiang and contributors.
// 剪枝加速移植自 ffxiv-island-workshop-tw (https://github.com/cxzzsf0896753245657-hue/ffxiv-island-workshop-tw)，Apache License 2.0。
using System;
using System.Collections.Generic;
using System.Linq;

namespace AetherKit.Game.Workshop;

/// <summary>
/// 進階簡化的單日雙佇列求解器（simplify_adv.rs）。
/// 先以最壞疊箱情況求出下限，再挑出非疊箱時理論值不低於下限的候選工序，兩兩組合模擬。
/// <para>
/// 不考慮成本、2~7 間工房時，<see cref="Solve"/> 與 <see cref="SolveBestBonus"/> 會先算出每個候選在 k 間工房執行時的收益上界，
/// 略過上界不可能進入結果的組合；結果與完整組合相同。
/// </para>
/// </summary>
public sealed class AdvancedSimplifySolver<U> : ISolverDual
    where U : ISolverSingle
{
    private readonly U solver;

    /// <summary>以單佇列求解器建立。</summary>
    public AdvancedSimplifySolver(U solver)
    {
        this.solver = solver;
    }

    /// <summary>候選序列與其上界。</summary>
    private sealed class Prepared
    {
        public readonly List<RecipeQueue> Candidates = new();
        /// <summary>Ub[i][k]：第 i 個候選由 k 間工房執行時，每間工房收益的上界。</summary>
        public readonly List<uint[]> Ub = new();
        public readonly WorkerQueue[] Pair = new WorkerQueue[2];
        public readonly WorkerBatch[] Output = new WorkerBatch[2];
    }

    /// <summary>剪枝只在「不計成本、2~7 間工房」時使用；其他情況走原始流程。</summary>
    private static bool CanPrune(SolverCtx ctx, byte workers)
        => !ctx.Limit.WithCost && workers >= 2 && workers <= 7;

    private static ushort CmpVal(bool withCost, ushort value, ushort cost)
        => withCost ? (ushort)Math.Max(0, value - cost) : value;

    /// <summary>求出候選序列（與原版完全相同的集合與順序）；withUb 時一併算出上界。</summary>
    private Prepared Prepare(SolverCtx ctx, sbyte[] demands, byte workers, bool withUb)
    {
        var withCost = ctx.Limit.WithCost;
        var repo = ctx.Repo;

        // 以最大工房數計算最壞疊箱時（各佇列組合的理論最小值）的最大值
        var maxBatch = solver.BestFast(ctx, demands, workers);
        var maxBatchVal = CmpVal(withCost, maxBatch.Value, maxBatch.Cost);

        // 補償多個工房的幹勁加成（全部為 u8 運算）
        float FactorOf(byte seq)
        {
            var seqM1 = (byte)(seq - 1);
            var num = (byte)(100 + (byte)(seqM1 * workers));
            var den = (byte)(100 + seqM1);
            return (float)num / (float)den;
        }
        var maxFactor = FactorOf(6);

        var start = ctx.Info.Tension;
        var cap = Math.Max(ctx.Info.MaxTension, start);
        var minTime = byte.MaxValue;
        for (var k = 0; k < repo.RecipeLen; k++)
        {
            ref readonly var r = ref repo.Recipe(k);
            if (r.CraftTime > 0 && ctx.Limit.Check(r))
                minTime = Math.Min(minTime, r.CraftTime);
        }
        var minTimeU = (uint)Math.Max(minTime, (byte)1);
        var kmax = Math.Min((int)workers, 7);

        var p = new Prepared();
        // 計算非疊箱時的最大值（各組合的理論最大值）
        solver.EnumThreshold(ctx, demands, 1, maxBatchVal, maxFactor, (in Batch b) =>
        {
            var value = Simulator.SatU16((float)((float)b.Value * FactorOf(b.Seq)));
            value = CmpVal(withCost, value, b.Cost);
            if (value < maxBatchVal)
                return;

            var recipe = new RecipeQueue();
            var ub = new uint[8];
            byte end = 0;
            for (var i = 0; i < b.Seq; i++)
            {
                int id = b.Steps[i];
                var s = repo.State(id, demands[id]);
                recipe[i] = s;
                if (withUb)
                {
                    // 幹勁取該步結束時可能達到的最大值；需求扣減只計自身疊箱
                    end = (byte)(end + s.CraftTime);
                    var ti = ctx.Info;
                    var add = workers * ((end > 0 ? end - 1u : 0u) / minTimeU);
                    ti.Tension = (byte)Math.Min(start + add, cap);
                    var own = b.GetProduceBefore(i, s.Id);
                    for (var k = 1; k <= kmax; k++)
                    {
                        uint v = Simulator.Simulate(ti, s, (byte)(own * k));
                        ub[k] += i == 0 ? v : v * 2;
                    }
                }
            }
            p.Candidates.Add(recipe);
            p.Ub.Add(ub);
        });
        return p;
    }

    /// <summary>兩條佇列的最佳工房分配（與原版相同的比較規則）。</summary>
    private static Batches EvalPair(SolverCtx ctx, byte workers, Prepared p, int i, int j)
    {
        var withCost = ctx.Limit.WithCost;
        var k = workers > 0 ? (byte)(workers - 1) : (byte)0;
        var maxBatches = Batches.New();
        ushort maxVal = 0;
        while (k > 0)
        {
            var other = (byte)(workers - k);
            if (k > other)
            {
                p.Pair[0] = new WorkerQueue(k, p.Candidates[i]);
                p.Pair[1] = new WorkerQueue(other, p.Candidates[j]);
            }
            else
            {
                p.Pair[0] = new WorkerQueue(other, p.Candidates[j]);
                p.Pair[1] = new WorkerQueue(k, p.Candidates[i]);
            }
            Simulator.SimulateMultiBatch(ctx.Info, p.Pair, p.Output);
            var batch = Batches.FromBatch(p.Output);
            var value = CmpVal(withCost, batch.Value, batch.Cost);
            if (value > maxVal)
            {
                maxVal = value;
                maxBatches = batch;
            }
            k -= 1;
        }
        return maxBatches;
    }

    /// <summary>全部工房執行同一佇列。</summary>
    private static Batches EvalSingle(SolverCtx ctx, byte workers, in RecipeQueue cand)
    {
        var info = ctx.Info;
        info.Workers = workers;
        Span<RecipeState> single = stackalloc RecipeState[6];
        var len = 0;
        for (var j = 0; j < 6; j++)
        {
            var r = cand[j];
            if (r.HasValue)
            {
                single[j] = r.Value;
                len += 1;
            }
            else
            {
                single[j] = RecipeState.Empty();
            }
        }
        var one = Simulator.SimulateBatch(info, single[..len]);
        Span<WorkerBatch> batches = stackalloc WorkerBatch[2];
        batches[0] = new WorkerBatch(workers, one);
        batches[1] = new WorkerBatch(0, Batch.New());
        return Batches.FromBatch(batches);
    }

    /// <summary>組合 (i, j) 在任一分配下的收益上界。</summary>
    private static uint PairBound(Prepared p, byte workers, int i, int j)
    {
        uint w = workers;
        uint m = 0;
        for (var k = 1; k < workers; k++)
            m = Math.Max(m, (uint)k * p.Ub[i][k] + (w - (uint)k) * p.Ub[j][workers - k]);
        return m;
    }

    private static uint SingleBound(Prepared p, byte workers, int i) => workers * p.Ub[i][workers];

    /// <inheritdoc/>
    public void SolveFn(SolverCtx ctx, sbyte[] demands, byte workers, BatchesCallback cb)
    {
        var p = Prepare(ctx, demands, workers, false);
        for (var i = 0; i < p.Candidates.Count; i++)
        {
            for (var j = i + 1; j < p.Candidates.Count; j++)
                cb(EvalPair(ctx, workers, p, i, j));
            cb(EvalSingle(ctx, workers, p.Candidates[i]));
        }
    }

    /// <summary>
    /// 前 MaxResult 名，由高到低排序（取代 <see cref="SolverDualExtensions.Solve"/>，結果相同）。
    /// 只略過「必定擠不進目前前 N 名」的組合。
    /// </summary>
    public Batches[] Solve(SolverCtx ctx, sbyte[] demands, byte workers)
    {
        var prune = CanPrune(ctx, workers);
        var p = Prepare(ctx, demands, workers, prune);
        var max = ctx.Limit.MaxResult;
        var withCost = ctx.Limit.WithCost;
        var heap = new RustBinaryHeap<Batches, BatchesOrd>(max + 1);

        void Push(Batches item)
        {
            item.CmpValue = CmpVal(withCost, item.Value, item.Cost);
            heap.Push(item);
            if (heap.Count > max)
                heap.Pop(out _);
        }

        // 堆積頂端是目前前 N 名中最低者
        uint Floor() => prune && heap.Count >= max ? heap.Peek().CmpValue : 0u;

        for (var i = 0; i < p.Candidates.Count; i++)
        {
            for (var j = i + 1; j < p.Candidates.Count; j++)
            {
                if (prune && PairBound(p, workers, i, j) < Floor())
                    continue;
                Push(EvalPair(ctx, workers, p, i, j));
            }
            if (prune && SingleBound(p, workers, i) < Floor())
                continue;
            Push(EvalSingle(ctx, workers, p.Candidates[i]));
        }
        return heap.IntoSortedVec();
    }

    /// <summary>
    /// 整週求解用的單日最佳解（排序值 = 收益 + bonus[幹勁增加量 / 工房數]）。
    /// 結果與預設實作（SolveBestFn）完全一致。
    /// </summary>
    public Batches SolveBestBonus(SolverCtx ctx, sbyte[] demands, byte workers, ushort[] bonus)
    {
        var w = Math.Max(ctx.Info.Workers, (byte)1);
        if (!CanPrune(ctx, workers))
            return this.SolveBestFn(ctx, demands, workers, (ushort v, in Batches b) => (ushort)(v + bonus[b.TensionAdd() / w]));

        var p = Prepare(ctx, demands, workers, true);
        var n = p.Candidates.Count;
        ushort Score(in Batches b) => (ushort)(b.Value + bonus[Math.Min(b.TensionAdd() / w, 5)]);
        uint bonusMax = 0;
        foreach (var x in bonus)
            bonusMax = Math.Max(bonusMax, x);

        // 先用上界最高的幾個候選求出實際可達的下界
        uint lower = 0;
        var order = Enumerable.Range(0, n).OrderByDescending(i => p.Ub[i][1]).ToArray(); // 穩定排序，同 Rust sort_by
        var top = Math.Min(n, 8);
        for (var x = 0; x < top; x++)
        {
            lower = Math.Max(lower, Score(EvalSingle(ctx, workers, p.Candidates[order[x]])));
            for (var y = x + 1; y < top; y++)
            {
                var (i, j) = (Math.Min(order[x], order[y]), Math.Max(order[x], order[y]));
                lower = Math.Max(lower, Score(EvalPair(ctx, workers, p, i, j)));
            }
        }

        // 依原始順序走訪，只略過上界嚴格低於目前目標者（同分仍取最先出現者）
        ushort maxVal = 0;
        var maxBatch = Batches.New();
        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                if (PairBound(p, workers, i, j) + bonusMax < Math.Max(lower, maxVal))
                    continue;
                var b = EvalPair(ctx, workers, p, i, j);
                var v = Score(b);
                if (maxVal < v)
                {
                    maxVal = v;
                    maxBatch = b;
                }
            }
            if (SingleBound(p, workers, i) + bonusMax >= Math.Max(lower, maxVal))
            {
                var b = EvalSingle(ctx, workers, p.Candidates[i]);
                var v = Score(b);
                if (maxVal < v)
                {
                    maxVal = v;
                    maxBatch = b;
                }
            }
        }
        return maxBatch;
    }
}
