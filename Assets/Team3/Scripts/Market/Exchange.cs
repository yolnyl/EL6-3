using System;
using System.Collections.Generic;

namespace Team3.Market
{
    /// <summary>
    /// 取引所。複数銘柄の価格とプレイヤーの資産を管理し、注文を約定させる。
    /// ネットワークには依存しない。サーバーが 1 つだけ持つ。
    /// </summary>
    public sealed class Exchange
    {
        public const int MinAssets = 3;
        public const int MaxAssets = 6;

        private readonly MarketSettings _settings;
        private readonly AssetMarket[] _assets;
        private readonly Dictionary<string, Portfolio> _players = new Dictionary<string, Portfolio>();
        private readonly List<Portfolio> _playerOrder = new List<Portfolio>();
        private readonly List<MarketEvent> _tickEvents = new List<MarketEvent>();
        private readonly List<(long tick, int asset, double percent)> _scheduledShocks = new List<(long, int, double)>();
        private readonly Queue<(long tick, long[] net)> _flowHistory = new Queue<(long, long[])>();
        private long _nextCommentaryTick;
        private int _commentaryRotation;
        private readonly Random _rng;

        public Exchange(MarketSettings settings, IReadOnlyList<AssetProfile> assets)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (assets == null) throw new ArgumentNullException(nameof(assets));
            if (assets.Count < MinAssets || assets.Count > MaxAssets)
                throw new ArgumentException($"銘柄数は {MinAssets}〜{MaxAssets} にしてください（指定: {assets.Count}）", nameof(assets));
            if (settings.TickSeconds <= 0)
                throw new ArgumentException("TickSeconds は正の値にしてください", nameof(settings));

            _rng = settings.Seed != 0 ? new Random(settings.Seed) : new Random();
            _assets = new AssetMarket[assets.Count];
            for (int i = 0; i < assets.Count; i++)
                _assets[i] = new AssetMarket(i, assets[i], settings);
        }

        public MarketSettings Settings => _settings;
        public int AssetCount => _assets.Length;
        public long TickCount { get; private set; }
        public bool IsTradingOpen { get; set; }
        public IReadOnlyList<Portfolio> Players => _playerOrder;

        public AssetMarket GetAsset(int index) => _assets[index];



        // ---------------------------------------------------------------- players

        /// <summary>プレイヤーを登録する。登録済みならそのまま返し、表示名だけ更新する。</summary>
        public Portfolio RegisterPlayer(string playerKey, string displayName)
        {
            if (string.IsNullOrEmpty(playerKey)) throw new ArgumentException("playerKey が空です", nameof(playerKey));

            if (_players.TryGetValue(playerKey, out var existing))
            {
                if (!string.IsNullOrEmpty(displayName)) existing.DisplayName = displayName;
                return existing;
            }

            var portfolio = new Portfolio(playerKey, displayName, _assets.Length, _settings.StartingCash);
            GrantStartingHoldings(portfolio);
            _players.Add(playerKey, portfolio);
            _playerOrder.Add(portfolio);
            return portfolio;
        }

        private void GrantStartingHoldings(Portfolio portfolio)
        {
            for (int i = 0; i < _assets.Length; i++)
                portfolio.Grant(i, _settings.StartingHoldings, _assets[i].Price);
        }

        public bool IsRegistered(string playerKey) => playerKey != null && _players.ContainsKey(playerKey);

        public bool TryGetPortfolio(string playerKey, out Portfolio portfolio)
        {
            if (playerKey == null)
            {
                portfolio = null;
                return false;
            }
            return _players.TryGetValue(playerKey, out portfolio);
        }

        public double GetNetWorth(Portfolio portfolio)
        {
            double total = portfolio.Cash;
            for (int i = 0; i < _assets.Length; i++)
                total += portfolio.GetHolding(i) * _assets[i].Price;
            return total;
        }

        /// <summary>資産額の多い順に並べた順位表。同額は同順位。</summary>
        public List<PlayerStanding> GetStandings()
        {
            var list = new List<PlayerStanding>(_playerOrder.Count);
            foreach (var p in _playerOrder)
            {
                list.Add(new PlayerStanding
                {
                    PlayerKey = p.PlayerKey,
                    DisplayName = p.DisplayName,
                    NetWorth = GetNetWorth(p),
                    Cash = p.Cash,
                });
            }

            list.Sort((a, b) => b.NetWorth.CompareTo(a.NetWorth));
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                s.Rank = i > 0 && Math.Abs(list[i - 1].NetWorth - s.NetWorth) < 1e-9 ? list[i - 1].Rank : i + 1;
                list[i] = s;
            }
            return list;
        }

        // ---------------------------------------------------------------- market

        /// <summary>
        /// 1 ティック進める。発生したイベントを返す（返したリストは次のティックで再利用される）。
        /// </summary>
        public IReadOnlyList<MarketEvent> Tick()
        {
            _tickEvents.Clear();
            double dt = _settings.TickSeconds;
            TickCount++;

            foreach (var asset in _assets)
                asset.Step(dt, _rng);

            // 予定していた急変動を起こす
            for (int i = _scheduledShocks.Count - 1; i >= 0; i--)
            {
                var s = _scheduledShocks[i];
                if (s.tick > TickCount) continue;
                _scheduledShocks.RemoveAt(i);
                _assets[s.asset].ApplyShock(s.percent);
                _tickEvents.Add(new MarketEvent { Tick = TickCount, Type = MarketEventType.Shock, AssetIndex = s.asset, Percent = s.percent });
            }

            // 新しい急変動を決める（多くは噂を流してから少し後に起こす）
            double eventChance = _settings.EventsPerMinute * dt / 60.0;
            if (_rng.NextDouble() < eventChance)
            {
                int index = PickEventAsset();
                double magnitude = (_settings.EventMinPercent +
                                    (_settings.EventMaxPercent - _settings.EventMinPercent) * _rng.NextDouble())
                                   * Math.Max(0, _assets[index].Profile.EventSensitivity);
                double percent = _rng.NextDouble() < 0.5 ? -magnitude : magnitude;

                if (_rng.NextDouble() < _settings.RumorChance)
                {
                    double lead = _settings.RumorLeadMinSeconds +
                                  (_settings.RumorLeadMaxSeconds - _settings.RumorLeadMinSeconds) * _rng.NextDouble();
                    long at = TickCount + Math.Max(1, (long)Math.Round(lead / dt));
                    _scheduledShocks.Add((at, index, percent));
                    bool truthful = _rng.NextDouble() < _settings.RumorAccuracy;
                    double hint = (percent >= 0) == truthful ? 1 : -1;
                    _tickEvents.Add(new MarketEvent { Tick = TickCount, Type = MarketEventType.Rumor, AssetIndex = index, Percent = hint });
                }
                else
                {
                    _assets[index].ApplyShock(percent);
                    _tickEvents.Add(new MarketEvent { Tick = TickCount, Type = MarketEventType.Shock, AssetIndex = index, Percent = percent });
                }
            }

            foreach (var asset in _assets)
                asset.RecordHistory();

            RecordFlow();
            AddCommentary();
            return _tickEvents;
        }

        // ---------------------------------------------------------------- commentary (市況・需給ニュース)

        private int WindowTicks => Math.Max(1, (int)Math.Round(_settings.CommentaryWindowSeconds / _settings.TickSeconds));

        private void RecordFlow()
        {
            var net = new long[_assets.Length];
            for (int i = 0; i < net.Length; i++) net[i] = _assets[i].VolumeBought - _assets[i].VolumeSold;
            _flowHistory.Enqueue((TickCount, net));
            while (_flowHistory.Count > 1 && TickCount - _flowHistory.Peek().tick > WindowTicks) _flowHistory.Dequeue();
        }

        /// <summary>直近の買い越し数量（負なら売り越し）。</summary>
        public long GetRecentNetFlow(int assetIndex)
        {
            if (_flowHistory.Count == 0) return 0;
            var oldest = _flowHistory.Peek().net;
            var a = _assets[assetIndex];
            return (a.VolumeBought - a.VolumeSold) - oldest[assetIndex];
        }

        /// <summary>直近（CommentaryWindowSeconds）の価格変化率。</summary>
        public double GetRecentChange(int assetIndex)
        {
            var history = _assets[assetIndex].History;
            int n = history.Count;
            if (n < 2) return 0;
            int back = Math.Min(n - 1, WindowTicks);
            float then = history[n - 1 - back];
            return then > 0 ? history[n - 1] / then - 1.0 : 0;
        }

        /// <summary>
        /// 一定間隔で、いちばん話題になる銘柄の市況（値動きの傾向）か需給（売買の偏り）のニュースを出す。
        /// </summary>
        private void AddCommentary()
        {
            int interval = Math.Max(1, (int)Math.Round(_settings.CommentaryIntervalSeconds / _settings.TickSeconds));
            if (_nextCommentaryTick == 0) _nextCommentaryTick = TickCount + interval;
            if (TickCount < _nextCommentaryTick) return;
            _nextCommentaryTick = TickCount + interval;
            _commentaryRotation++;

            // 需給: 買い・売りがいちばん偏っている銘柄（参加者の総資金に対して目立つ量のとき）
            int flowAsset = -1;
            double flowScore = 0;
            for (int i = 0; i < _assets.Length; i++)
            {
                double value = Math.Abs(GetRecentNetFlow(i)) * _assets[i].Price;
                if (value > flowScore)
                {
                    flowScore = value;
                    flowAsset = i;
                }
            }
            bool flowNotable = flowAsset >= 0 && flowScore >= _settings.StartingCash * Math.Max(1, _playerOrder.Count) * 0.05;

            // 市況: 直近でいちばん大きく動いた銘柄
            int trendAsset = -1;
            double trendAbs = 0;
            for (int i = 0; i < _assets.Length; i++)
            {
                double c = Math.Abs(GetRecentChange(i));
                if (c > trendAbs)
                {
                    trendAbs = c;
                    trendAsset = i;
                }
            }
            bool trendNotable = trendAsset >= 0 && trendAbs >= _settings.TrendNewsThreshold;

            // 両方あれば交互に出す
            bool useFlow = flowNotable && (!trendNotable || _commentaryRotation % 2 == 0);
            if (useFlow)
            {
                _tickEvents.Add(new MarketEvent
                {
                    Tick = TickCount, Type = MarketEventType.Flow, AssetIndex = flowAsset, Volume = GetRecentNetFlow(flowAsset),
                });
            }
            else if (trendNotable)
            {
                _tickEvents.Add(new MarketEvent
                {
                    Tick = TickCount, Type = MarketEventType.Trend, AssetIndex = trendAsset, Percent = GetRecentChange(trendAsset),
                });
            }
        }

        /// <summary>イベントの対象銘柄を選ぶ。効きやすさ 0 の銘柄は選ばない。</summary>
        private int PickEventAsset()
        {
            var candidates = new List<int>(_assets.Length);
            for (int i = 0; i < _assets.Length; i++)
                if (_assets[i].Profile.EventSensitivity > 0) candidates.Add(i);
            return candidates.Count > 0 ? candidates[_rng.Next(candidates.Count)] : _rng.Next(_assets.Length);
        }

        /// <summary>価格・全プレイヤーの資産を初期状態に戻す（プレイヤー登録は残す）。</summary>
        public void ResetRound()
        {
            IsTradingOpen = false;
            TickCount = 0;
            _scheduledShocks.Clear();
            _flowHistory.Clear();
            _nextCommentaryTick = 0;
            foreach (var asset in _assets) asset.Reset();
            foreach (var p in _playerOrder)
            {
                p.ResetTo(_settings.StartingCash);
                GrantStartingHoldings(p);
            }
        }

        public void OpenTrading()
        {
            foreach (var asset in _assets) asset.MarkOpen();
            IsTradingOpen = true;
        }

        // ---------------------------------------------------------------- orders

        /// <summary>
        /// 成行注文。signedQuantity は買いが正、売りが負。
        /// clampToAvailable が true のとき、資金・保有数が足りなければ可能な最大数量に減らして約定する。
        /// </summary>
        public TradeReceipt ExecuteOrder(string playerKey, int assetIndex, int signedQuantity, bool clampToAvailable = false)
        {
            if (!IsTradingOpen) return TradeReceipt.Fail(TradeResult.MarketClosed, assetIndex, signedQuantity);
            if (!TryGetPortfolio(playerKey, out var portfolio))
                return TradeReceipt.Fail(TradeResult.UnknownPlayer, assetIndex, signedQuantity);
            if (assetIndex < 0 || assetIndex >= _assets.Length)
                return TradeReceipt.Fail(TradeResult.InvalidAsset, assetIndex, signedQuantity);
            if (signedQuantity == 0 || signedQuantity == int.MinValue)
                return TradeReceipt.Fail(TradeResult.InvalidQuantity, assetIndex, signedQuantity);

            int quantity = Math.Abs(signedQuantity);
            if (quantity > _settings.MaxOrderQuantity)
            {
                if (!clampToAvailable) return TradeReceipt.Fail(TradeResult.InvalidQuantity, assetIndex, signedQuantity);
                quantity = _settings.MaxOrderQuantity;
            }

            var asset = _assets[assetIndex];
            return signedQuantity > 0
                ? Buy(portfolio, asset, quantity, clampToAvailable)
                : Sell(portfolio, asset, quantity, clampToAvailable);
        }

        /// <summary>現在の資金で買える最大数量（インパクトとスプレッド込み）。</summary>
        public int GetMaxBuyQuantity(Portfolio portfolio, int assetIndex)
        {
            var asset = _assets[assetIndex];
            int lo = 0;
            int hi = _settings.MaxOrderQuantity;
            while (lo < hi)
            {
                int mid = lo + (hi - lo + 1) / 2;
                if (BuyCost(asset, mid) <= portfolio.Cash) lo = mid;
                else hi = mid - 1;
            }
            return lo;
        }

        private TradeReceipt Buy(Portfolio portfolio, AssetMarket asset, int quantity, bool clamp)
        {
            if (BuyCost(asset, quantity) > portfolio.Cash)
            {
                if (!clamp) return TradeReceipt.Fail(TradeResult.InsufficientCash, asset.Index, quantity);
                quantity = GetMaxBuyQuantity(portfolio, asset.Index);
                if (quantity <= 0) return TradeReceipt.Fail(TradeResult.InsufficientCash, asset.Index, quantity);
            }

            double mid = asset.ApplyOrder(quantity, _settings.PermanentImpactRatio);
            double unit = mid * (1 + _settings.SpreadRate);
            double total = unit * quantity;
            portfolio.ApplyBuy(asset.Index, quantity, total);
            return new TradeReceipt
            {
                Result = TradeResult.Success, AssetIndex = asset.Index, Quantity = quantity, UnitPrice = unit, Total = total,
            };
        }

        private TradeReceipt Sell(Portfolio portfolio, AssetMarket asset, int quantity, bool clamp)
        {
            int holding = portfolio.GetHolding(asset.Index);
            if (holding < quantity)
            {
                if (!clamp || holding <= 0) return TradeReceipt.Fail(TradeResult.InsufficientHoldings, asset.Index, -quantity);
                quantity = holding;
            }

            double mid = asset.ApplyOrder(-quantity, _settings.PermanentImpactRatio);
            double unit = mid * (1 - _settings.SpreadRate);
            double total = unit * quantity;
            portfolio.ApplySell(asset.Index, quantity, total);
            return new TradeReceipt
            {
                Result = TradeResult.Success, AssetIndex = asset.Index, Quantity = -quantity, UnitPrice = unit, Total = total,
            };
        }

        private double BuyCost(AssetMarket asset, int quantity)
        {
            return asset.PreviewMidExecutionPrice(quantity) * (1 + _settings.SpreadRate) * quantity;
        }
    }
}
