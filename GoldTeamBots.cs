// GoldTeamBots for cTrader: gold, 1-minute chart.
// Team = Opp. Momentum + ADX trend + Opp. All. Demo accounts only.
using System;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    public enum TeamVersion { WithoutTrend, Original, WithoutTrendNews, WithoutNews }

    [Robot(AccessRights = AccessRights.None, TimeZone = TimeZones.UTC)]
    public class GoldTeamBots : Robot
    {
        [Parameter("Version", DefaultValue = TeamVersion.WithoutTrend)]
        public TeamVersion Team { get; set; }
        [Parameter("Starting capital (USD)", DefaultValue = 1000)]
        public double Capital { get; set; }
        [Parameter("Risk % per trade", DefaultValue = 5.0)]
        public double RiskPercent { get; set; }
        [Parameter("Range candles", DefaultValue = 14, MinValue = 2, MaxValue = 50)]
        public int RangeBars { get; set; }
        [Parameter("Stop multiplier", DefaultValue = 3.0)]
        public double StopMult { get; set; }
        [Parameter("Minimum stop %", DefaultValue = 0.2)]
        public double MinStopPct { get; set; }
        [Parameter("Reward : risk", DefaultValue = 2.0)]
        public double RewardRisk { get; set; }

        private ExponentialMovingAverage _fast, _slow;
        private RelativeStrengthIndex _rsi;
        private DirectionalMovementSystem _dms;
        private BollingerBands _bands;

        protected override void OnStart()
        {
            if (Account.IsLive || TimeFrame != TimeFrame.Minute)
            {
                Print("Use a DEMO account and a 1-minute chart.");
                Stop();
                return;
            }
            _fast = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 21);
            _slow = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 50);
            _rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, 14);
            _dms = Indicators.DirectionalMovementSystem(14);
            _bands = Indicators.BollingerBands(Bars.ClosePrices, 20, 2.0, MovingAverageType.Simple);
        }

        private double O(int i) { return Bars.OpenPrices.Last(i); }
        private double H(int i) { return Bars.HighPrices.Last(i); }
        private double L(int i) { return Bars.LowPrices.Last(i); }
        private double C(int i) { return Bars.ClosePrices.Last(i); }

        // No new trades 15:30-18:00 and 23:00-02:00 Kenya time
        private bool Frozen()
        {
            var t = Server.TimeInUtc.AddHours(3);
            int m = t.Hour * 60 + t.Minute;
            return (m >= 930 && m < 1080) || m >= 1380 || m < 120;
        }

        protected override void OnBar()
        {
            if (Bars.Count < 100 || Frozen()) return;

            double close = C(1), avg = 0;
            for (int i = 1; i <= RangeBars; i++) avg += H(i) - L(i);
            avg /= RangeBars;

            double fast = _fast.Result.Last(1), slow = _slow.Result.Last(1);
            double fastPrev = _fast.Result.Last(2), slowPrev = _slow.Result.Last(2);
            double rsi = _rsi.Result.Last(1), adx = _dms.ADX.Last(1);

            // Voters: +1 buy, -1 sell, 0 none
            int trend = fast > slow && close > fast ? 1 : fast < slow && close < fast ? -1 : 0;
            int meanRev = close < _bands.Bottom.Last(1) ? 1 : close > _bands.Top.Last(1) ? -1 : 0;

            double hi20 = H(2), lo20 = L(2);
            for (int i = 3; i <= 21; i++) { hi20 = Math.Max(hi20, H(i)); lo20 = Math.Min(lo20, L(i)); }
            int breakout = close > hi20 ? 1 : close < lo20 ? -1 : 0;

            int momentum = rsi > 55 && close > C(11) ? 1 : rsi < 45 && close < C(11) ? -1 : 0;

            double hi50 = H(1), lo50 = L(1);
            for (int i = 2; i <= 50; i++) { hi50 = Math.Max(hi50, H(i)); lo50 = Math.Min(lo50, L(i)); }
            double pos = hi50 > lo50 ? (close - lo50) / (hi50 - lo50) : 0.5;
            int range = adx < 20 && pos < 0.2 ? 1 : adx < 20 && pos > 0.8 ? -1 : 0;

            int reversal = 0;
            if (C(2) < O(2) && close > O(1) && close > O(2) && O(1) <= C(2)) reversal = 1;
            if (C(2) > O(2) && close < O(1) && close < O(2) && O(1) >= C(2)) reversal = -1;

            int disciplined = 0;
            bool calm = rsi >= 40 && rsi <= 60;
            if (calm && fast > slow && fastPrev > slowPrev && L(2) <= fastPrev && close > H(2)) disciplined = 1;
            if (calm && fast < slow && fastPrev < slowPrev && H(2) >= fastPrev && close < L(2)) disciplined = -1;

            // NOT real news: follows an unusually big candle
            int news = H(1) - L(1) > 2.5 * avg ? (close > O(1) ? 1 : -1) : 0;

            bool useTrend = Team == TeamVersion.Original || Team == TeamVersion.WithoutNews;
            bool useNews = Team == TeamVersion.WithoutTrend || Team == TeamVersion.Original;
            int votes = meanRev + breakout + momentum + range + reversal + disciplined
                        + (useTrend ? trend : 0) + (useNews ? news : 0);

            int oppAll = votes >= 2 ? -1 : votes <= -2 ? 1 : 0;
            int adxBot = adx > 25 ? (_dms.DIPlus.Last(1) > _dms.DIMinus.Last(1) ? 1 : -1) : 0;

            double stopPips = Math.Max(StopMult * avg, close * MinStopPct / 100.0) / Symbol.PipSize;
            Open(-momentum, "OppMom", stopPips);
            Open(adxBot, "ADX", stopPips);
            Open(oppAll, "OppAll", stopPips);
        }

        private void Open(int dir, string bot, double stopPips)
        {
            string prefix = "GT-" + Team + "-";
            string label = prefix + bot;
            if (dir == 0 || Positions.Find(label, SymbolName) != null) return;

            // Size trades as if the account were Capital, not the full demo balance
            double balance = Capital + History
                .Where(h => h.SymbolName == SymbolName && h.Label != null && h.Label.StartsWith(prefix))
                .Sum(h => h.NetProfit);
            if (balance <= 0) return;

            double volume = Symbol.VolumeForFixedRisk(balance * RiskPercent / 100.0, stopPips, RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin) return;
            volume = Math.Min(volume, Symbol.VolumeInUnitsMax);

            var result = ExecuteMarketOrder(dir > 0 ? TradeType.Buy : TradeType.Sell,
                SymbolName, volume, label, stopPips, stopPips * RewardRisk);
            if (!result.IsSuccessful) Print("Order failed: " + result.Error);
        }
    }
}
