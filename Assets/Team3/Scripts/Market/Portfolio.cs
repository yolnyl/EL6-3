using System;

namespace Team3.Market
{
    /// <summary>
    /// プレイヤー 1 人分の資産。サーバーが正本を持つ。
    /// </summary>
    public sealed class Portfolio
    {
        private readonly int[] _holdings;
        private readonly double[] _costBasis;

        public Portfolio(string playerKey, string displayName, int assetCount, double startingCash)
        {
            PlayerKey = playerKey;
            DisplayName = displayName;
            _holdings = new int[assetCount];
            _costBasis = new double[assetCount];
            Cash = startingCash;
        }

        /// <summary>プレイヤーを識別するキー（再接続しても同じ）。</summary>
        public string PlayerKey { get; }

        public string DisplayName { get; set; }

        public double Cash { get; private set; }

        public int TradeCount { get; private set; }

        public int AssetCount => _holdings.Length;

        public int GetHolding(int assetIndex) => _holdings[assetIndex];

        /// <summary>保有分の平均取得単価。保有 0 のときは 0。</summary>
        public double GetAverageCost(int assetIndex)
        {
            int qty = _holdings[assetIndex];
            return qty > 0 ? _costBasis[assetIndex] / qty : 0;
        }

        public event Action<int, int> Bought;
        public event Action<int, int> Sold;

        internal void ApplyBuy(int assetIndex, int quantity, double total)
        {
            Cash -= total;
            _holdings[assetIndex] += quantity;
            _costBasis[assetIndex] += total;
            TradeCount++;

            Bought?.Invoke(assetIndex, quantity);
        }

        internal void ApplySell(int assetIndex, int quantity, double total)
        {
            double avg = GetAverageCost(assetIndex);
            Cash += total;
            _holdings[assetIndex] -= quantity;
            _costBasis[assetIndex] = _holdings[assetIndex] > 0
                ? Math.Max(0, _costBasis[assetIndex] - avg * quantity)
                : 0;
            TradeCount++;

            Sold?.Invoke(assetIndex, quantity);
        }

        internal void ResetTo(double startingCash)
        {
            Cash = startingCash;
            Array.Clear(_holdings, 0, _holdings.Length);
            Array.Clear(_costBasis, 0, _costBasis.Length);
            TradeCount = 0;
        }

        /// <summary>初期保有として配る。取得単価は配った時点の価格とする。</summary>
        internal void Grant(int assetIndex, int quantity, double unitPrice)
        {
            if (quantity <= 0) return;
            _holdings[assetIndex] += quantity;
            _costBasis[assetIndex] += unitPrice * quantity;
        }
    }
}
