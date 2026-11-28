using System;
using System.Collections.Generic;
using Team3.Game.Client;
using Team3.Market;
using Unity.Netcode;
using UnityEngine;


namespace Team3.Game.Network
{
    /// <summary>
    /// 取引セッション本体。シーンに 1 つだけ置く NetworkObject。
    ///
    /// サーバー（進行役 PC）: <see cref="Exchange"/> を持ち、価格を進め、注文を約定させ、結果を配信する。
    /// クライアント（プレイヤー）: 受け取った状態を <see cref="LocalState"/> に反映し、注文を送る。
    /// 価格や資産の計算はすべてサーバーだけで行うので、クライアントは不正に数値を変えられない。
    /// </summary>
    public class MarketSession : NetworkBehaviour
    {
        private const int LeaderboardTopCount = 10;
        private const int ResultsChunkSize = 25;
        private const int MaxNameLength = 16;
        private const float MinOrderInterval = 0.1f;

        [SerializeField] private MarketConfig _config;

        public static MarketSession Instance { get; private set; }

        /// <summary>ローカルの表示用状態。クライアントでも進行役 PC でも使う。</summary>
        public ClientMarketState LocalState { get; } = new ClientMarketState();

        /// <summary>このクライアントが参加時に名乗る名前（接続前に UI が設定する）。</summary>
        public static string LocalPlayerName { get; set; } = "";

        public readonly NetworkVariable<GamePhase> Phase = new NetworkVariable<GamePhase>(GamePhase.Lobby);

        /// <summary>取引終了予定のサーバー時刻（NetworkManager.ServerTime.Time 基準）。</summary>
        public readonly NetworkVariable<double> PhaseEndTime = new NetworkVariable<double>(0);

        /// <summary>接続中のプレイヤー数。</summary>
        public readonly NetworkVariable<int> ConnectedPlayers = new NetworkVariable<int>(0);

        /// <summary>サーバーで取引が終了したときに呼ばれる。最終順位（＝最終的な数値）を次のゲームへ渡すためのフック。</summary>
        public event Action<IReadOnlyList<PlayerStanding>> ServerTradingFinished;

        /// <summary>サーバーでプレイヤーの登録（参加・再接続）が済んだとき。戦闘中の途中参加者へ戦闘データを送る用。</summary>
        public event Action<ulong> ServerPlayerRegistered;

        /// <summary>このクライアントのサーバー上の番号（順位表で自分を見分ける用）。未登録は -1。</summary>
        public int LocalPlayerId { get; private set; } = -1;

        public MarketConfig Config => _config;
        public Exchange ServerExchange => _exchange;

        



        /// <summary>GameTest 用のボット参加者をサーバーに登録する。</summary>
        public bool RegisterTestPlayers(int botCount)
        {
            if (!IsServer || _exchange == null) return false;

            _clientToKey.Clear();
            _keyToClient.Clear();
            _keyToPlayerId.Clear();
            for (int i = 0; i < Mathf.Clamp(botCount, 1, 12); i++)
            {
                string key = "game-test-" + i;
                _exchange.RegisterPlayer(key, i == 0 ? "You" : "Bot " + i);
                _keyToPlayerId[key] = i;
            }
            LocalPlayerId = 0;
            ConnectedPlayers.Value = 0;
            return true;
        }

        /// <summary>取引終了までの残り秒数。</summary>
        public double RemainingSeconds
        {
            get
            {
                if (Phase.Value != GamePhase.Trading || NetworkManager == null) return 0;
                return Math.Max(0, PhaseEndTime.Value - NetworkManager.ServerTime.Time);
            }
        }

        // ---------------------------------------------------------------- server state

        private Exchange _exchange;
        private readonly Dictionary<ulong, string> _clientToKey = new Dictionary<ulong, string>();
        private readonly Dictionary<string, ulong> _keyToClient = new Dictionary<string, ulong>();
        private readonly Dictionary<string, int> _keyToPlayerId = new Dictionary<string, int>();
        private readonly Dictionary<ulong, float> _lastOrderTime = new Dictionary<ulong, float>();
        private double _tickAccumulator;
        private float _leaderboardTimer;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogError("[MarketSession] シーンに複数あります", this);
                return;
            }
            Instance = this;
        }

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        public override void OnNetworkSpawn()
        {
            LocalState.Clear();
            LocalPlayerId = -1;

            if (IsServer)
            {
                if (_config == null)
                {
                    Debug.LogError("[MarketSession] MarketConfig が設定されていません", this);
                    return;
                }
                _exchange = new Exchange(_config.Settings, _config.Assets);
                _clientToKey.Clear();
                _keyToClient.Clear();
                _keyToPlayerId.Clear();
                _lastOrderTime.Clear();
                Phase.Value = GamePhase.Lobby;
                ConnectedPlayers.Value = 0;
                NetworkManager.OnClientDisconnectCallback += OnServerClientDisconnected;
                RefreshServerLocalState();
            }

            if (IsClient && !IsServer)
            {
                RegisterRpc(NetworkConnector.PlayerKey, LocalPlayerName ?? "");
            }
        }

        public override void OnNetworkDespawn()
        {
            if (IsServer && NetworkManager != null)
                NetworkManager.OnClientDisconnectCallback -= OnServerClientDisconnected;
            _exchange = null;
        }

        // ================================================================ server: 進行操作

        /// <summary>取引を開始する（サーバーのみ）。</summary>
        public void StartTrading(float seconds)
        {
            if (!IsServer || _exchange == null) return;
            if (Phase.Value == GamePhase.Trading) return;
            if (Phase.Value != GamePhase.Lobby) ResetRound();

            _exchange.OpenTrading();
            _tickAccumulator = 0;
            _leaderboardTimer = 0;
            PhaseEndTime.Value = NetworkManager.ServerTime.Time + Math.Max(1f, seconds);
            Phase.Value = GamePhase.Trading;

            var open = CurrentOpenPrices();
            OpenPricesRpc(open);
            LocalState.SetOpenPrices(open);
            LocalState.AddNews(ClientMarketState.TradingStartedText);
        }

        /// <summary>フェーズを切り替える（サーバーのみ。戦闘フェーズは BattleSession が使う）。</summary>
        public void SetPhase(GamePhase phase)
        {
            if (IsServer) Phase.Value = phase;
        }

        /// <summary>プレイヤーキーからサーバー上の番号を引く（サーバーのみ）。見つからなければ -1。</summary>
        public int GetPlayerId(string playerKey)
        {
            return playerKey != null && _keyToPlayerId.TryGetValue(playerKey, out int id) ? id : -1;
        }

        /// <summary>残り時間を延長・短縮する（サーバーのみ）。</summary>
        public void AddTime(float seconds)
        {
            if (!IsServer || Phase.Value != GamePhase.Trading) return;
            double now = NetworkManager.ServerTime.Time;
            PhaseEndTime.Value = Math.Max(now + 1, PhaseEndTime.Value + seconds);
        }

        /// <summary>取引を終了して最終結果を確定する（サーバーのみ）。</summary>
        public void EndTrading()
        {
            if (!IsServer || Phase.Value != GamePhase.Trading) return;

            _exchange.IsTradingOpen = false;
            Phase.Value = GamePhase.Finished;

            var standings = _exchange.GetStandings();
            var entries = ToEntries(standings, standings.Count);
            foreach (var (chunk, offset) in Chunks(entries))
                FinalResultsRpc(chunk, offset, entries.Length);
            LocalState.SetFinalResults(entries);
            LocalState.AddNews(ClientMarketState.TradingFinishedText);
            BroadcastLeaderboard();

            ServerTradingFinished?.Invoke(standings);
        }

        /// <summary>価格と全員の資産を初期化してロビーへ戻す（サーバーのみ）。</summary>
        public void ResetRound()
        {
            if (!IsServer || _exchange == null) return;

            _exchange.ResetRound();
            Phase.Value = GamePhase.Lobby;
            PhaseEndTime.Value = 0;
            RefreshServerLocalState();

            foreach (var pair in _clientToKey)
                SendSnapshot(pair.Key, pair.Value);
        }

        // ================================================================ server: ループ

        private void Update()
        {
            if (!IsServer || _exchange == null || Phase.Value != GamePhase.Trading) return;

            double tick = _exchange.Settings.TickSeconds;
            _tickAccumulator += Time.unscaledDeltaTime;
            int steps = 0;
            while (_tickAccumulator >= tick && steps < 10)
            {
                _tickAccumulator -= tick;
                ServerTick();
                steps++;
            }
            if (steps >= 10) _tickAccumulator = 0; // 長時間止まっていたら追いつこうとしない

            _leaderboardTimer += Time.unscaledDeltaTime;
            if (_leaderboardTimer >= _config.LeaderboardInterval)
            {
                _leaderboardTimer = 0;
                BroadcastLeaderboard();
            }

            if (NetworkManager.ServerTime.Time >= PhaseEndTime.Value)
                EndTrading();
        }

        private void ServerTick()
        {
            var events = _exchange.Tick();
            var prices = CurrentPrices();

            PriceTickRpc(_exchange.TickCount, prices);
            LocalState.AppendPrices(_exchange.TickCount, prices);

            foreach (var e in events)
            {
                MarketNewsRpc(e.Type, e.AssetIndex, (float)e.Percent, e.Volume);
                LocalState.AddEvent(e.Type, e.AssetIndex, (float)e.Percent, e.Volume);
            }
        }

        private void BroadcastLeaderboard()
        {
            var standings = _exchange.GetStandings();
            var top = ToEntries(standings, LeaderboardTopCount);
            int count = standings.Count;
            LeaderboardRpc(top, count);

            foreach (var s in standings)
            {
                if (_keyToClient.TryGetValue(s.PlayerKey, out var clientId) && _clientToKey.ContainsKey(clientId))
                    RankRpc(s.Rank, count, RpcTarget.Single(clientId, RpcTargetUse.Temp));
            }

            LocalState.SetLeaderboard(ToEntries(standings, standings.Count), 0, count);
        }

        // ================================================================ server: 接続管理

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RegisterRpc(string playerKey, string displayName, RpcParams rpcParams = default)
        {
            if (_exchange == null) return;
            ulong sender = rpcParams.Receive.SenderClientId;

            string key = string.IsNullOrWhiteSpace(playerKey) ? "client-" + sender : playerKey.Trim();
            if (key.Length > 64) key = key.Substring(0, 64);

            // 同じキーで別の端末がすでに接続中なら、別プレイヤーとして扱う
            if (_keyToClient.TryGetValue(key, out var other) && other != sender && _clientToKey.ContainsKey(other))
                key = key + "#" + sender;

            if (_clientToKey.TryGetValue(sender, out var oldKey) && oldKey != key)
                _keyToClient.Remove(oldKey);

            bool isNew = !_exchange.IsRegistered(key);
            string name = SanitizeName(displayName, _exchange.Players.Count + (isNew ? 1 : 0));
            _exchange.RegisterPlayer(key, name);
            if (!_keyToPlayerId.ContainsKey(key)) _keyToPlayerId[key] = _keyToPlayerId.Count;

            _clientToKey[sender] = key;
            _keyToClient[key] = sender;
            ConnectedPlayers.Value = _clientToKey.Count;

            SendSnapshot(sender, key);
            LocalState.SetLeaderboard(ToEntries(_exchange.GetStandings(), int.MaxValue), 0, _exchange.Players.Count);
            LocalState.AddNews(isNew ? $"{name} さんが参加しました" : $"{name} さんが再接続しました");
            Debug.Log($"[MarketSession] {(isNew ? "join" : "rejoin")}: {name} (client {sender})");
            ServerPlayerRegistered?.Invoke(sender);
        }

        private void OnServerClientDisconnected(ulong clientId)
        {
            _lastOrderTime.Remove(clientId);
            if (!_clientToKey.TryGetValue(clientId, out var key)) return;

            _clientToKey.Remove(clientId);
            if (_keyToClient.TryGetValue(key, out var bound) && bound == clientId) _keyToClient.Remove(key);
            ConnectedPlayers.Value = _clientToKey.Count;

            // 資産は残しておき、同じキーで再接続したら引き継ぐ
            if (_exchange != null && _exchange.TryGetPortfolio(key, out var p))
                LocalState.AddNews($"{p.DisplayName} さんが切断しました");
        }

        /// <summary>参加・再接続・リセット時に、そのクライアントへ現在の状態を一式送る。</summary>
        private void SendSnapshot(ulong clientId, string key)
        {
            MarketInfoRpc(BuildMarketInfo(), _exchange.Settings.HistoryLength, _exchange.TickCount, _keyToPlayerId[key],
                RpcTarget.Single(clientId, RpcTargetUse.Temp));

            for (int i = 0; i < _exchange.AssetCount; i++)
                HistoryRpc(i, _exchange.GetAsset(i).History.ToArray(), RpcTarget.Single(clientId, RpcTargetUse.Temp));

            if (_exchange.TryGetPortfolio(key, out var p))
                PortfolioRpc(PortfolioData.From(p), RpcTarget.Single(clientId, RpcTargetUse.Temp));

            if (Phase.Value == GamePhase.Finished)
            {
                var entries = ToEntries(_exchange.GetStandings(), int.MaxValue);
                foreach (var (chunk, offset) in Chunks(entries))
                    FinalResultsTargetedRpc(chunk, offset, entries.Length, RpcTarget.Single(clientId, RpcTargetUse.Temp));
            }
        }

        /// <summary>結果一覧を 1 メッセージに収まる大きさに分ける。空でも 1 回は送る。</summary>
        private static IEnumerable<(LeaderboardEntry[] chunk, int offset)> Chunks(LeaderboardEntry[] entries)
        {
            if (entries.Length == 0)
            {
                yield return (Array.Empty<LeaderboardEntry>(), 0);
                yield break;
            }
            for (int offset = 0; offset < entries.Length; offset += ResultsChunkSize)
            {
                var chunk = new LeaderboardEntry[Math.Min(ResultsChunkSize, entries.Length - offset)];
                Array.Copy(entries, offset, chunk, 0, chunk.Length);
                yield return (chunk, offset);
            }
        }

        // ================================================================ server: 注文

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SubmitOrderRpc(int assetIndex, int signedQuantity, bool clampToAvailable, RpcParams rpcParams = default)
        {
            if (_exchange == null) return;
            ulong sender = rpcParams.Receive.SenderClientId;
            var target = RpcTarget.Single(sender, RpcTargetUse.Temp);

            if (!_clientToKey.TryGetValue(sender, out var key))
            {
                OrderResultRpc(TradeReceiptData.From(TradeReceipt.Fail(TradeResult.UnknownPlayer, assetIndex, signedQuantity)), target);
                return;
            }

            float now = Time.unscaledTime;
            if (_lastOrderTime.TryGetValue(sender, out var last) && now - last < MinOrderInterval)
                return; // 連打対策：短すぎる間隔の注文は無視
            _lastOrderTime[sender] = now;

            var receipt = _exchange.ExecuteOrder(key, assetIndex, signedQuantity, clampToAvailable);
            OrderResultRpc(TradeReceiptData.From(receipt), target);

            if (receipt.Result == TradeResult.Success && _exchange.TryGetPortfolio(key, out var p))
                PortfolioRpc(PortfolioData.From(p), RpcTarget.Single(sender, RpcTargetUse.Temp));
        }

        // ================================================================ client: 送信

        /// <summary>成行注文を送る。quantity は買いが正、売りが負。</summary>
        public void SubmitOrder(int assetIndex, int signedQuantity, bool clampToAvailable = false)
        {
            if (!IsSpawned || !IsClient) return;
            SubmitOrderRpc(assetIndex, signedQuantity, clampToAvailable);
        }

        // ================================================================ client: 受信

        [Rpc(SendTo.ClientsAndHost, Delivery = RpcDelivery.Reliable)]
        private void PriceTickRpc(long tick, float[] prices)
        {
            if (IsServer) return;
            LocalState.AppendPrices(tick, prices);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void MarketNewsRpc(MarketEventType type, int assetIndex, float percent, long volume)
        {
            if (IsServer) return;
            LocalState.AddEvent(type, assetIndex, percent, volume);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void OpenPricesRpc(float[] openPrices)
        {
            if (IsServer) return;
            LocalState.SetOpenPrices(openPrices);
            LocalState.AddNews(ClientMarketState.TradingStartedText);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void LeaderboardRpc(LeaderboardEntry[] top, int playerCount)
        {
            if (IsServer) return;
            LocalState.SetLeaderboard(top, LocalState.MyRank, playerCount);
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void RankRpc(int rank, int playerCount, RpcParams rpcParams)
        {
            LocalState.SetLeaderboard(LocalState.Leaderboard, rank, playerCount);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void FinalResultsRpc(LeaderboardEntry[] chunk, int offset, int total)
        {
            if (IsServer) return;
            ReceiveResultsChunk(chunk, offset, total);
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void FinalResultsTargetedRpc(LeaderboardEntry[] chunk, int offset, int total, RpcParams rpcParams)
        {
            ReceiveResultsChunk(chunk, offset, total);
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void MarketInfoRpc(MarketInfoData info, int historyCapacity, long tick, int playerId, RpcParams rpcParams)
        {
            LocalPlayerId = playerId;
            LocalState.Clear();
            LocalState.SetMarketInfo(info, historyCapacity);
            LocalState.AppendPrices(tick, Array.Empty<float>());
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void HistoryRpc(int assetIndex, float[] history, RpcParams rpcParams)
        {
            LocalState.SetHistory(assetIndex, history);
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void PortfolioRpc(PortfolioData data, RpcParams rpcParams)
        {
            LocalState.SetPortfolio(data);
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void OrderResultRpc(TradeReceiptData receipt, RpcParams rpcParams)
        {
            LocalState.NotifyOrder(receipt);
        }

        private LeaderboardEntry[] _resultsBuffer;

        private void ReceiveResultsChunk(LeaderboardEntry[] chunk, int offset, int total)
        {
            if (offset == 0 || _resultsBuffer == null || _resultsBuffer.Length != total)
                _resultsBuffer = new LeaderboardEntry[Math.Max(0, total)];
            if (chunk != null && offset >= 0)
                Array.Copy(chunk, 0, _resultsBuffer, offset, Math.Min(chunk.Length, total - offset));
            if (offset + (chunk?.Length ?? 0) >= total)
                LocalState.SetFinalResults(_resultsBuffer);
        }

        // ================================================================ helpers

        private void RefreshServerLocalState()
        {
            LocalState.Clear();
            LocalState.SetMarketInfo(BuildMarketInfo(), _exchange.Settings.HistoryLength);
            for (int i = 0; i < _exchange.AssetCount; i++)
                LocalState.SetHistory(i, _exchange.GetAsset(i).History.ToArray());
            LocalState.SetLeaderboard(ToEntries(_exchange.GetStandings(), int.MaxValue), 0, _exchange.Players.Count);
        }

        private MarketInfoData BuildMarketInfo()
        {
            var names = new string[_exchange.AssetCount];
            for (int i = 0; i < names.Length; i++) names[i] = _exchange.GetAsset(i).Name;
            var s = _exchange.Settings;
            return new MarketInfoData
            {
                AssetNames = names,
                OpenPrices = CurrentOpenPrices(),
                StartingCash = s.StartingCash,
                SpreadRate = (float)s.SpreadRate,
                MaxOrderQuantity = s.MaxOrderQuantity,
                TickSeconds = (float)s.TickSeconds,
            };
        }

        private float[] CurrentPrices()
        {
            var prices = new float[_exchange.AssetCount];
            for (int i = 0; i < prices.Length; i++) prices[i] = (float)_exchange.GetAsset(i).Price;
            return prices;
        }

        private float[] CurrentOpenPrices()
        {
            var prices = new float[_exchange.AssetCount];
            for (int i = 0; i < prices.Length; i++) prices[i] = (float)_exchange.GetAsset(i).OpenPrice;
            return prices;
        }

        private LeaderboardEntry[] ToEntries(List<PlayerStanding> standings, int max)
        {
            int count = Math.Min(max, standings.Count);
            var entries = new LeaderboardEntry[count];
            for (int i = 0; i < count; i++)
            {
                var s = standings[i];
                _keyToPlayerId.TryGetValue(s.PlayerKey, out int id);
                entries[i] = new LeaderboardEntry { Rank = s.Rank, PlayerId = id, DisplayName = s.DisplayName, NetWorth = s.NetWorth };
            }
            return entries;
        }

        private static string SanitizeName(string name, int fallbackNumber)
        {
            name = (name ?? "").Trim().Replace("\n", "").Replace("\r", "");
            if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
            return name.Length > 0 ? name : "プレイヤー" + fallbackNumber;
        }
    }
}
