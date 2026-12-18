using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AetherKit.Core;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace AetherKit.Game;

/// <summary>
/// 讀 Eureka Tracker 網站（cookiebox0501.github.io/Eureka-Tracker）的回報，有 NM 出現、冷卻快結束、新島重置時通知。
///
/// 網站把資料放在 Firebase 即時資料庫，未登入也能讀。這裡用 Firebase 的串流（Server-Sent Events）
/// 只訂閱需要的四塊（state 底下的 spawns、instanceResets、activeEvents、oldIsland），有變動才會收到，不輪詢、也不抓歷史紀錄。
/// oldIsland 是新島重置時網站搬過去的舊島資料（保留 15 分鐘），裡面還沒打完的 NM 跟網站一樣列在進行中、標「舊島」。
/// 只讀不寫：回報還是要去網站上按。
///
/// 背景執行緒只負責收資料；比對和通知在遊戲執行緒（<see cref="Tick"/>）做。
/// </summary>
public sealed class EurekaTracker : IDisposable
{
    public const string SiteUrl = "https://cookiebox0501.github.io/Eureka-Tracker/";
    private const string DatabaseUrl = "https://eureka-tracker-64cc3-default-rtdb.asia-southeast1.firebasedatabase.app/eureka";

    /// <summary>網站的 NM 冷卻：出現後 120 分鐘。</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(120);

    /// <summary>NM 出現後存活 30 分鐘，超過就不算「出現中」。</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>回報時間比這個舊的就不通知（重新連線時收到的舊資料）。</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    private static readonly HttpClient http = CreateClient();
    private static readonly FeatureLog log = FeatureLog.For("eurekatracker");

    private readonly Plugin plugin;
    private readonly FirebaseStream spawnsStream = new("state/spawns");
    private readonly FirebaseStream resetsStream = new("state/instanceResets");
    private readonly FirebaseStream eventsStream = new("state/activeEvents");
    private readonly FirebaseStream oldIslandStream = new("state/oldIsland");

    private CancellationTokenSource? cts;
    private DateTime nextTick;

    // 提示音還要響幾次、下一次什麼時候響（連續響，比較不會漏聽）
    private static readonly TimeSpan SoundInterval = TimeSpan.FromSeconds(1.2);
    private int soundsLeft;
    private DateTime nextSound;

    // 上一次比對的內容；null = 還沒拿到第一份完整資料
    private Snapshot? previous;

    private readonly Dictionary<string, long> notifiedSpawn = new();
    private readonly Dictionary<string, long> notifiedCooldown = new();

    public EurekaTracker(Plugin plugin) => this.plugin = plugin;

    private EurekaTrackerConfig Config => plugin.Config.EurekaTracker;

    private FirebaseStream[] Streams => new[] { spawnsStream, resetsStream, eventsStream, oldIslandStream };

    public bool Running => cts != null;

    /// <summary>最新一份資料（給頁面畫 NM 列表）。</summary>
    public Snapshot? Current { get; private set; }

    public DateTime? LastUpdate => Streams.Select(s => s.LastData).Max();

    public string Status
    {
        get
        {
            if (!Running) return "已停止";

            var failed = Streams.FirstOrDefault(s => s.Error != null);
            if (failed != null) return $"連線失敗：{failed.Error}，{Math.Max(0, (int)(failed.RetryAt - DateTime.Now).TotalSeconds)} 秒後重試";

            return Streams.All(s => s.Synced) ? "已同步" : "連線中";
        }
    }

    public void Start()
    {
        if (cts != null) return;

        cts = new CancellationTokenSource();
        previous = null;
        log.Write("開始連線");

        foreach (var stream in Streams)
        {
            var token = cts.Token;
            Task.Run(() => stream.Run(token), token);
        }
    }

    public void Stop()
    {
        if (cts == null) return;

        cts.Cancel();
        cts.Dispose();
        cts = null;
        Current = null;
        previous = null;
        StopSound();
        log.Write("停止連線");
    }

    /// <summary>遊戲執行緒每幀呼叫；每秒比對一次，有事就通知。</summary>
    public void Tick()
    {
        PlayPendingSound();

        if (!Running || DateTime.Now < nextTick) return;
        nextTick = DateTime.Now.AddSeconds(1);

        if (!Streams.All(s => s.Synced)) return;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var current = new Snapshot(ReadTimes(spawnsStream), ReadTimes(resetsStream), ReadEvents(eventsStream), ReadOldEvents(oldIslandStream), now);
        Current = current;

        if (previous != null)
        {
            CheckSpawns(previous, current);
            CheckResets(previous, current);
        }

        CheckCooldowns(current);
        previous = current;
    }

    private void CheckSpawns(Snapshot before, Snapshot now)
    {
        var candidates = new List<(string NmId, long At)>();

        foreach (var (id, at) in now.Spawns)
        {
            if (!before.Spawns.TryGetValue(id, out var old) || at > old)
                candidates.Add((id, at));
        }

        foreach (var (id, ev) in now.Events)
        {
            if (!before.Events.ContainsKey(id))
                candidates.Add((ev.NmId, ev.SpawnedAt));
        }

        foreach (var (nmId, at) in candidates)
        {
            if (now.Now - at > Fresh.TotalMilliseconds) continue;

            // 同一次出現會同時改 spawns 和 activeEvents，也可能被別人修正時間：5 分鐘內只通知一次
            if (notifiedSpawn.TryGetValue(nmId, out var last) && Math.Abs(at - last) < 5 * 60 * 1000) continue;

            var nm = EurekaTrackerData.Find(nmId);
            if (nm == null)
            {
                log.Write($"不認得的 NM：{nmId}");
                continue;
            }

            notifiedSpawn[nmId] = at;

            if (!Config.NotifiesSpawn(nm.Id))
            {
                log.Write($"出現（不通知）：{nm.Name}");
                continue;
            }

            log.Write($"出現：{nm.Name}");
            Notify.Info("優雷卡NM追蹤", $"{EurekaTrackerData.ZoneName(nm.Zone)}：{nm.Name} 出現了");
            if (Config.PlaySound) soundsLeft = Math.Clamp(Config.SoundRepeat, 1, 10);
        }
    }

    private void CheckResets(Snapshot before, Snapshot now)
    {
        foreach (var (zone, at) in now.Resets)
        {
            if (before.Resets.TryGetValue(zone, out var old) && at <= old) continue;
            if (now.Now - at > Fresh.TotalMilliseconds) continue;

            log.Write($"新島：{zone}");
            if (Config.NotifyReset)
                Notify.Info("優雷卡NM追蹤", $"{EurekaTrackerData.ZoneName(zone)}：有人回報新島，NM 紀錄已重置");
        }
    }

    private void CheckCooldowns(Snapshot now)
    {
        var lead = TimeSpan.FromMinutes(Math.Max(1, Config.CooldownLeadMinutes)).TotalMilliseconds;

        foreach (var nmId in Config.WatchCooldown)
        {
            var nm = EurekaTrackerData.Find(nmId);
            if (nm == null || now.LastSpawn(nm) is not { } spawn) continue;

            var left = spawn + Cooldown.TotalMilliseconds - now.Now;
            if (left <= 0 || left > lead) continue;
            if (notifiedCooldown.TryGetValue(nmId, out var done) && done == spawn) continue;

            notifiedCooldown[nmId] = spawn;
            var minutes = (int)Math.Ceiling(left / 60000);
            log.Write($"冷卻快結束：{nm.Name}，剩 {minutes} 分");
            Notify.Info("優雷卡NM追蹤", $"{EurekaTrackerData.ZoneName(nm.Zone)}：{nm.Name} 冷卻剩 {minutes} 分鐘");
        }
    }

    private static Dictionary<string, long> ReadTimes(FirebaseStream stream)
    {
        var result = new Dictionary<string, long>();
        stream.Read(root =>
        {
            foreach (var (key, value) in root)
            {
                if (value is JsonValue v && v.TryGetValue<double>(out var ms))
                    result[key] = (long)ms;
            }
        });
        return result;
    }

    private static Dictionary<string, ActiveEvent> ReadEvents(FirebaseStream stream)
    {
        var result = new Dictionary<string, ActiveEvent>();
        stream.Read(root => AddEvents(root, false, result));
        return result;
    }

    /// <summary>oldIsland：島 → { activeEvents, spawns, resetAt }，只要裡面的 activeEvents。</summary>
    private static Dictionary<string, ActiveEvent> ReadOldEvents(FirebaseStream stream)
    {
        var result = new Dictionary<string, ActiveEvent>();
        stream.Read(root =>
        {
            foreach (var (_, island) in root)
            {
                if (island?["activeEvents"] is JsonObject events)
                    AddEvents(events, true, result);
            }
        });
        return result;
    }

    private static void AddEvents(JsonObject events, bool old, Dictionary<string, ActiveEvent> result)
    {
        foreach (var (key, value) in events)
        {
            if (value is not JsonObject ev) continue;
            if (ev["nmId"] is not JsonValue nm || !nm.TryGetValue<string>(out var nmId)) continue;
            var at = ev["spawnedAt"] is JsonValue s && s.TryGetValue<double>(out var ms) ? (long)ms : 0;
            var pull = ev["pullSecondsLeft"] is JsonValue p && p.TryGetValue<double>(out var sec) ? (int)sec : DefaultPullSecondsLeft;
            var manual = ev["pullSetBy"] is JsonValue b && b.TryGetValue<string>(out var by) && by == "manual";
            var reporter = ev["reportedBy"]?["name"] is JsonValue r && r.TryGetValue<string>(out var name) ? name : null;
            result[key] = new ActiveEvent(nmId, at, pull, manual, reporter, old);
        }
    }

    /// <summary>提示音還在連續響。</summary>
    public bool SoundPlaying => soundsLeft > 0;

    /// <summary>停掉還沒響完的提示音（追蹤視窗有操作、模組關掉時）。</summary>
    public void StopSound() => soundsLeft = 0;

    private void PlayPendingSound()
    {
        if (soundsLeft <= 0 || DateTime.Now < nextSound) return;

        PlaySound(Config.SoundEffect);
        soundsLeft--;
        nextSound = DateTime.Now + SoundInterval;
    }

    /// <summary>
    /// 播遊戲的聊天提示音（跟聊天欄打 &lt;se.1&gt;～&lt;se.16&gt; 同一組）。要在遊戲執行緒呼叫。
    /// </summary>
    public static void PlaySound(int effect) =>
        UIGlobals.PlayChatSoundEffect((uint)Math.Clamp(effect, 1, 16)); // [遊戲函式]

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AetherKit");
        return client;
    }

    public void Dispose() => Stop();

    /// <summary>網站預設的「開打時間」：NM 剩 27 分（出現後 3 分鐘）開打。</summary>
    private const int DefaultPullSecondsLeft = 1620;

    /// <summary>
    /// 進行中的一隻 NM。PullSecondsLeft = NM 剩幾秒時開打；Manual = 有人改過開打時間；
    /// Old = 新島重置前在舊島出現、還沒打完的。
    /// </summary>
    public readonly record struct ActiveEvent(string NmId, long SpawnedAt, int PullSecondsLeft, bool Manual, string? Reporter, bool Old)
    {
        /// <summary>距開打幾秒，負的 = 已開打幾秒。</summary>
        public double SecondsUntilPull(long nowMs) => Lifetime.TotalSeconds - (nowMs - SpawnedAt) / 1000.0 - PullSecondsLeft;
    }

    /// <summary>即將可觸發的一隻。InMs = 幾毫秒後可觸發（0 = 現在）；ConditionLeft = 條件還能維持幾秒。</summary>
    public readonly record struct Upcoming(EurekaTrackerData.Nm Nm, long InMs, string Reason, double? ConditionLeft);

    /// <summary>網站「即將可觸發」只列 10 分鐘內的。</summary>
    private const long UpcomingWithinMs = 10 * 60 * 1000;

    public enum NmState
    {
        NoRecord,
        Active,
        Cooldown,
        Ready
    }

    /// <summary>某個時間點的資料。時間都是 Unix 毫秒。</summary>
    public sealed record Snapshot(
        Dictionary<string, long> Spawns,
        Dictionary<string, long> Resets,
        Dictionary<string, ActiveEvent> Events,
        Dictionary<string, ActiveEvent> OldEvents,
        long Now)
    {
        /// <summary>進行中：還在存活時間內的，現在的島在前、舊島在後，各自先出現的在前（跟網站一樣）。</summary>
        public List<ActiveEvent> ActiveList()
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return Events.Values.Concat(OldEvents.Values)
                .Where(e => EurekaTrackerData.Find(e.NmId) != null && now - e.SpawnedAt < Lifetime.TotalMilliseconds)
                .OrderBy(e => e.Old)
                .ThenBy(e => e.SpawnedAt)
                .ToList();
        }

        /// <summary>
        /// 即將可觸發：主要 NM 裡現在可以觸發、或 10 分鐘內冷卻結束且天氣／夜晚條件成立的，越快的在前。
        /// 規則照網站的 getUpcomingTriggers。
        /// </summary>
        public List<Upcoming> UpcomingList()
        {
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var nowSec = nowMs / 1000;
            var result = new List<Upcoming>();

            foreach (var nm in EurekaTrackerData.Nms.Where(n => n.Main))
            {
                var last = LastSpawn(nm);
                var cdLeft = last is { } at ? Math.Max(0, at + (long)Cooldown.TotalMilliseconds - nowMs) : 0;

                var weather = nm.Weather != null ? EurekaWeather.Find(nm.Zone, nm.Weather, nowSec) : null;
                var night = nm.Night ? EurekaWeather.Night(nowMs) : ((bool Night, double SecondsLeft)?)null;

                var weatherOk = nm.Weather == null || weather is { Current: true };
                var nightOk = !nm.Night || night is { Night: true };
                var conditionOk = weatherOk && nightOk;

                // 條件全部成立還要多久（多個條件取最晚的）
                long conditionIn = 0;
                if (!conditionOk)
                {
                    if (!weatherOk && weather is { } w) conditionIn = Math.Max(conditionIn, w.StartsIn * 1000);
                    if (!nightOk && night is { } n) conditionIn = Math.Max(conditionIn, (long)(n.SecondsLeft * 1000));
                    if (conditionIn == 0) conditionIn = long.MaxValue;
                }

                string MissingLabel()
                {
                    var labels = new List<string>();
                    if (!weatherOk) labels.Add(nm.Weather!);
                    if (!nightOk) labels.Add("夜晚");
                    return string.Join(" + ", labels);
                }

                long? inMs = null;
                var reason = string.Empty;

                if (!nm.HasCondition)
                {
                    if (last == null || cdLeft <= 0) (inMs, reason) = (0, "可以觸發");
                    else if (cdLeft <= UpcomingWithinMs) (inMs, reason) = (cdLeft, "冷卻結束");
                }
                else if (last == null)
                {
                    if (conditionOk) (inMs, reason) = (0, "可以觸發");
                    else if (conditionIn <= UpcomingWithinMs) (inMs, reason) = (conditionIn, MissingLabel());
                }
                else
                {
                    var effective = Math.Max(cdLeft, conditionIn);
                    if (effective <= UpcomingWithinMs)
                    {
                        inMs = effective;
                        reason = effective <= 0 ? "可以觸發" : cdLeft >= conditionIn ? "冷卻結束" : MissingLabel();
                    }
                }

                if (inMs is not { } eta) continue;

                // 現在就能觸發、又有條件的：條件還能維持多久（取最先結束的）
                double? conditionLeft = null;
                if (eta <= 0 && nm.HasCondition && conditionOk)
                {
                    var left = new List<double>();
                    if (weather is { Current: true } cw) left.Add(cw.EndsIn);
                    if (night is { Night: true } cn) left.Add(cn.SecondsLeft);
                    if (left.Count > 0) conditionLeft = left.Min();
                }

                result.Add(new Upcoming(nm, eta, reason, conditionLeft));
            }

            return result.OrderBy(u => u.InMs).ToList();
        }

        /// <summary>這隻 NM 上次出現的時間；新島重置之後沒出現過就是 null（跟網站一樣）。</summary>
        public long? LastSpawn(EurekaTrackerData.Nm nm)
        {
            if (!Spawns.TryGetValue(nm.Id, out var at)) return null;
            if (Resets.TryGetValue(nm.Zone, out var reset) && reset >= at) return null;
            return at;
        }

        /// <summary>狀態和剩幾毫秒（冷卻中才有意義）。</summary>
        public (NmState State, long Left) StateOf(EurekaTrackerData.Nm nm)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (Events.Values.Any(e => e.NmId == nm.Id && now - e.SpawnedAt < Lifetime.TotalMilliseconds))
                return (NmState.Active, 0);

            if (LastSpawn(nm) is not { } at) return (NmState.NoRecord, 0);

            var left = at + (long)Cooldown.TotalMilliseconds - now;
            return left > 0 ? (NmState.Cooldown, left) : (NmState.Ready, 0);
        }
    }

    /// <summary>
    /// Firebase 即時資料庫的一個串流：連上後先收到整份（put "/"），之後只收變動（put／patch 某個路徑）。
    /// 斷線、逾時就等一下重連，重連會再收到整份，所以本地資料一定跟網站一致。
    /// </summary>
    private sealed class FirebaseStream
    {
        private static readonly TimeSpan Stall = TimeSpan.FromSeconds(90); // Firebase 每 30 秒送 keep-alive

        private readonly string child;
        private readonly object gate = new();
        private JsonObject root = new();

        public FirebaseStream(string child) => this.child = child;

        public volatile bool Synced;
        public string? Error { get; private set; }
        public DateTime RetryAt { get; private set; }
        public DateTime? LastData { get; private set; }

        public void Read(Action<JsonObject> reader)
        {
            lock (gate) reader(root);
        }

        public async Task Run(CancellationToken token)
        {
            var delay = TimeSpan.FromSeconds(5);

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Listen(token);
                    delay = TimeSpan.FromSeconds(5);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    Error = e is OperationCanceledException ? "太久沒有回應" : e.Message;
                    log.Write($"{child} 連線失敗：{e.Message}");
                }

                Synced = false;
                if (token.IsCancellationRequested) break;

                RetryAt = DateTime.Now + delay;
                try { await Task.Delay(delay, token); }
                catch (OperationCanceledException) { break; }

                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 120));
            }

            Synced = false;
        }

        private async Task Listen(CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{DatabaseUrl}/{child}.json");
            request.Headers.Accept.ParseAdd("text/event-stream");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            await using var body = await response.Content.ReadAsStreamAsync(token);
            using var reader = new StreamReader(body);

            string? eventName = null;
            while (true)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                stall.CancelAfter(Stall);

                var line = await reader.ReadLineAsync(stall.Token);
                if (line == null) throw new IOException("連線被關閉");

                if (line.StartsWith("event:"))
                {
                    eventName = line[6..].Trim();
                    continue;
                }

                if (!line.StartsWith("data:")) continue;

                var data = line[5..].Trim();
                switch (eventName)
                {
                    case "put":
                    case "patch":
                        Apply(data, eventName == "patch");
                        break;
                    case "cancel":
                    case "auth_revoked":
                        throw new IOException("網站拒絕讀取");
                }
            }
        }

        private void Apply(string data, bool patch)
        {
            if (JsonNode.Parse(data) is not JsonObject message) return;

            var path = message["path"]?.GetValue<string>() ?? "/";
            var value = message["data"];
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

            lock (gate)
            {
                if (patch && value is JsonObject changes)
                {
                    foreach (var (key, item) in changes.ToList())
                        Set(parts.Append(key).ToArray(), item);
                }
                else
                {
                    Set(parts, value);
                }

                LastData = DateTime.Now;
            }

            Error = null;
            Synced = true;
        }

        private void Set(string[] parts, JsonNode? value)
        {
            value = value?.DeepClone();

            if (parts.Length == 0)
            {
                root = value as JsonObject ?? new JsonObject();
                return;
            }

            var node = root;
            foreach (var part in parts[..^1])
            {
                if (node[part] is not JsonObject next)
                {
                    if (value == null) return; // 要刪的東西本來就不在
                    node[part] = next = new JsonObject();
                }

                node = next;
            }

            if (value == null) node.Remove(parts[^1]);
            else node[parts[^1]] = value;
        }
    }
}
