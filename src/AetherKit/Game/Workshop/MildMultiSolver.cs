// Ported from mji-craftwork (https://github.com/ffxiv-cyou/ffxiv-island-sanctuary-craftwork), Apache License 2.0. Copyright (c) Jim Jiang and contributors.
using System;
using System.Collections.Generic;

namespace AetherKit.Game.Workshop;

/// <summary>
/// Mild 全域多佇列求解器（Rust 的 MildMulitSolver）。
/// 以每天的最佳雙佇列解組成整週解，求解順序做排列組合，並估計幹勁對後續的影響。
/// 內含以（幹勁, 當日需求）為鍵的快取；輸入（配方、歡迎度、限制）改變時需呼叫 <see cref="ClearCache"/>。
/// </summary>
public sealed class MildMultiSolver<S> : IGMultiSolver
    where S : ISolverDual
{
    private readonly S solver;
    private readonly Dictionary<ulong, Batches> cache = new();

    /// <summary>以單日雙佇列求解器建立。</summary>
    public MildMultiSolver(S solver)
    {
        this.solver = solver;
    }

    /// <summary>清除快取。</summary>
    public void ClearCache() => cache.Clear();

    /// <inheritdoc/>
    public int Parts => 6 * 5;

    /// <inheritdoc/>
    public (Batches?[] Result, ushort Value) SolvePart(SolverCtx ctx, DemandPattern[] pat, int partId)
    {
        var current = new Batches?[6];
        var max = new Batches?[6];
        ushort maxVal = 0;
        var demand = new sbyte[pat.Length];
        var seq = new byte[6];

        var id1 = partId / 5; // 第一天位置
        var id2 = partId % 5; // 第二天位置
        if (id2 >= id1)
            id2 += 1;
        // 更新 seq（除錯用）
        seq[0] = (byte)(id1 + 2);
        seq[1] = (byte)(id2 + 2);

        // 更新需求變動
        var batch = AddAt(ctx, pat, demand, current, id1);
        batch.ProduceAdd(demand);
        batch = AddAt(ctx, pat, demand, current, id2);
        batch.ProduceAdd(demand);

        Dfs(ctx, pat, demand, current, 2, seq, ref max, ref maxVal);

        return (max, maxVal);
    }

    private void Dfs(SolverCtx ctx, DemandPattern[] pat, sbyte[] demandSub, Batches?[] current, byte depth, byte[] seq, ref Batches?[] max, ref ushort maxVal)
    {
        for (var i = 0; i < 6; i++)
        {
            if (current[i].HasValue)
                continue;

            var batch = AddAt(ctx, pat, demandSub, current, i);

            seq[depth] = (byte)(i + 2);
            if (depth >= 4)
            {
                // 全部求解完畢
                var (realBatch, val, cost) = CalcValue(ctx, pat, current, 0, 0);
                var valCmp = ctx.Limit.WithCost ? (ushort)(val - cost) : val;

                if (valCmp > maxVal)
                {
                    maxVal = valCmp;
                    max = realBatch;
                }
            }
            else
            {
                // 需求變動值
                batch.ProduceAdd(demandSub);

                Dfs(ctx, pat, demandSub, current, (byte)(depth + 1), seq, ref max, ref maxVal);

                // 還原需求變動值
                batch.ProduceSub(demandSub);
            }
            seq[depth] = 0;
            current[i] = null;
        }
    }

    private Batches AddAt(SolverCtx ctx, DemandPattern[] pat, sbyte[] demandSub, Batches?[] current, int i)
    {
        var workers = ctx.Info.Workers;

        // 目前幹勁
        byte tension = 0;
        for (var k = 0; k < i; k++)
        {
            var b = current[k];
            if (!b.HasValue)
                continue;
            tension = (byte)(tension + b.Value.TensionAdd());
        }

        // 目前幹勁可能為後續帶來的收益增加量
        var tensionDelta = new ushort[6];
        if (tension < ctx.Info.MaxTension)
        {
            for (var j = 0; j < tensionDelta.Length; j++)
            {
                var t = (byte)(tension + (byte)((byte)j * workers));
                t = Math.Min(t, ctx.Info.MaxTension);

                var (_, value, _) = CalcValue(ctx, pat, current, i + 1, t);
                tensionDelta[j] = value;
            }
        }

        // 需求值
        var info = ctx.Info;
        info.Tension = tension;

        var demand = Prediction.GetDemands(pat, (byte)(i + 1));
        var n = Math.Min(demand.Length, demandSub.Length);
        for (var k = 0; k < n; k++)
            demand[k] = (sbyte)(demand[k] - demandSub[k]);

        // 排序值還取決於 tensionDelta（由之後已排定的天數決定），原版的鍵只有（幹勁, 需求），
        // 命中時會拿到在別種後續安排下算出的解；把 tensionDelta 也算進鍵
        var hash = FnvHash(tension, demand, tensionDelta);
        if (!cache.TryGetValue(hash, out var batch))
        {
            // 計算最佳：以當天實際幹勁求解（原版誤用 ctx 裡的初始幹勁；修正取自 ffxiv-island-workshop-tw）
            var dayCtx = new SolverCtx(ctx.Repo, info, ctx.Limit);
            batch = solver.SolveBestBonus(dayCtx, demand, info.Workers, tensionDelta);
            cache[hash] = batch;
        }

        current[i] = batch;
        return batch;
    }

    /// <summary>計算一週的總收益。</summary>
    private static (Batches?[] Result, ushort Value, ushort Cost) CalcValue(SolverCtx ctx, DemandPattern[] pat, Batches?[] current, int begin, byte tension)
        => WeekSim.Dual(ctx, pat, current, begin, tension);

    private const ulong InitialState = 0xcbf29ce484222325;
    private const ulong Prime = 0x100000001b3;

    /// <summary>FNV 雜湊（與原版相同：i8 以符號延伸轉 u64）。</summary>
    internal static ulong FnvHash(byte tension, sbyte[] demands, ushort[] tensionDelta)
    {
        unchecked
        {
            var hash = (InitialState ^ tension) * Prime;
            for (var i = 0; i < demands.Length; i++)
            {
                hash ^= (ulong)(long)demands[i];
                hash *= Prime;
            }
            for (var i = 0; i < tensionDelta.Length; i++)
            {
                hash ^= tensionDelta[i];
                hash *= Prime;
            }
            return hash;
        }
    }
}
