using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace HandViewerMod
{
    public sealed class HandCardGroup
    {
        public HandCard Card;
        public int Count;
    }

    public sealed class HandDisplayState
    {
        public bool Outdated;
        public bool IsWarning;
        public int UnknownTailCount;
        public int MissingFromLocalCount;
        public string BadgeText;
        public string AgeText;
    }

    public sealed class HandStripModel
    {
        /// <summary>进入对局自动展开后展示秒数：仅在 <c>AutoCollapseSeconds &gt; 0</c>
        /// （已配置自动收回）时使用；为 0（不自动收回）时自动展开后也不收回。</summary>
        public const int AutoExpandDisplaySeconds = 30;
        const long HoverResumeGraceMs = 1000;
        public static int CardsPerRow(int count, bool doubleRow)
            => count <= 0 ? 1 : (count - 1) / (doubleRow ? 2 : 1) + 1;
        public long PlayerId { get; private set; }
        public bool Open { get; private set; }
        public bool Hovered { get; private set; }
        long closeAt;
        long remainingOnPause;
        int activeCollapseSeconds;
        public void Bind(long playerId)
        {
            if (PlayerId == playerId) return;
            PlayerId = playerId; Open = false; Hovered = false;
            closeAt = 0; remainingOnPause = 0; activeCollapseSeconds = 0;
        }
        public bool Toggle(long now = 0, int autoCollapseSeconds = 0)
        {
            if (PlayerId == 0) return false;
            Open = !Open;
            activeCollapseSeconds = Open && autoCollapseSeconds > 0 ? autoCollapseSeconds : 0;
            remainingOnPause = 0;
            if (!Open || activeCollapseSeconds <= 0) closeAt = 0;
            else if (Hovered) { closeAt = 0; remainingOnPause = activeCollapseSeconds * 1000L; }
            else closeAt = now + activeCollapseSeconds * 1000L;
            return Open;
        }
        /// <summary>进入对局自动展开：幂等地打开（已打开不翻转），
        /// 按传入的收回秒数定时；0 表示不自动收回。</summary>
        public void OpenForEntry(long now, int collapseSeconds)
        {
            if (PlayerId == 0) return;
            Open = true;
            activeCollapseSeconds = collapseSeconds > 0 ? collapseSeconds : 0;
            remainingOnPause = 0;
            if (activeCollapseSeconds <= 0) closeAt = 0;
            else if (Hovered) { closeAt = 0; remainingOnPause = activeCollapseSeconds * 1000L; }
            else closeAt = now + activeCollapseSeconds * 1000L;
        }
        /// <summary>悬停在手牌条上时暂停自动收回倒计时，离开后恢复（至少保留 1 秒缓冲）。</summary>
        public void SetHovered(bool isHovered, long now)
        {
            if (Hovered == isHovered) return;
            Hovered = isHovered;
            if (!Open || activeCollapseSeconds <= 0) return;
            if (isHovered)
            {
                if (closeAt > 0)
                {
                    remainingOnPause = Math.Max(HoverResumeGraceMs, closeAt - now);
                    closeAt = 0;
                }
            }
            else if (remainingOnPause > 0)
            {
                closeAt = now + remainingOnPause;
                remainingOnPause = 0;
            }
        }
        /// <summary>收到新采样后顺延自动收回时间，避免请求耗时挤占阅读时间。</summary>
        public void ExtendCollapseOnSample(long now)
        {
            if (!Open || activeCollapseSeconds <= 0) return;
            long durationMs = activeCollapseSeconds * 1000L;
            if (Hovered) remainingOnPause = Math.Max(remainingOnPause, durationMs);
            else if (closeAt > 0) closeAt = Math.Max(closeAt, now + durationMs);
        }
        /// <summary>是否是不自动展开的自己：仅跳过自身手牌，其余照常展开。</summary>
        public bool IsOwn(long selfId) => selfId > 0 && PlayerId == selfId;
        /// <summary>自动展开的展示时长：配置了自动收回时展示 30 秒后自动收回，
        /// 未配置（0）时不自动收回。</summary>
        public static int EntryCollapseSeconds(int autoCollapseSeconds)
            => autoCollapseSeconds > 0 ? AutoExpandDisplaySeconds : 0;
        /// <summary>返回自动收回剩余比例（0–1）；未启用自动收回或已收起时返回 -1。</summary>
        public float CollapseProgressRemaining(long now)
        {
            if (!Open || activeCollapseSeconds <= 0) return -1f;
            float totalMs = activeCollapseSeconds * 1000f;
            if (Hovered)
            {
                if (remainingOnPause <= 0) return 1f;
                return Clamp01(remainingOnPause / totalMs);
            }
            if (closeAt <= 0) return -1f;
            return Clamp01((closeAt - now) / totalMs);
        }
        static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);
        public void Tick(long now)
        {
            if (Open && !Hovered && closeAt > 0 && now >= closeAt)
            {
                Open = false; closeAt = 0; remainingOnPause = 0; activeCollapseSeconds = 0;
            }
        }
        public static HandDisplayState EvaluateDisplay(PlayerHand hand, int? localHandCount,
            bool isStale, bool isRunning, bool hasError, long lastSampledAtMs, long now)
        {
            var state = new HandDisplayState { AgeText = FormatAge(lastSampledAtMs, now) };
            if (hand == null || !hand.handKnown)
            {
                state.Outdated = isStale || isRunning || hasError;
                state.IsWarning = hasError;
                return state;
            }

            int snapshotCount = hand.cards?.Count ?? 0;
            int diff = localHandCount.HasValue && localHandCount.Value >= 0 ? localHandCount.Value - snapshotCount : 0;
            state.UnknownTailCount = diff > 0 ? diff : 0;
            state.MissingFromLocalCount = diff < 0 ? -diff : 0;
            bool countMismatch = diff != 0;

            state.Outdated = isStale || isRunning || hasError || countMismatch;
            state.IsWarning = hasError || countMismatch;

            string diffTag = diff > 0 ? " +" + diff : diff < 0 ? " " + diff : "";
            if (hasError) state.BadgeText = "重试中" + diffTag;
            else if (isRunning) state.BadgeText = countMismatch ? "同步中" + diffTag : "同步中…";
            else if (countMismatch) state.BadgeText = diff > 0 ? "待同步 +" + diff : "已减少 " + diff;
            else if (isStale) state.BadgeText = "待更新";
            return state;
        }
        public static string FormatAge(long lastSampledAtMs, long now)
        {
            if (lastSampledAtMs <= 0 || now < lastSampledAtMs) return "—";
            long seconds = (now - lastSampledAtMs) / 1000L;
            if (seconds < 2) return "刚刚";
            if (seconds < 60) return seconds + "秒前";
            return (seconds / 60) + "分前";
        }
        public static List<HandCardGroup> Group(PlayerHand hand)
        {
            var result = new List<HandCardGroup>();
            if (hand == null || !hand.handKnown || hand.cards == null) return result;
            foreach (var card in hand.cards)
            {
                HandCardGroup found = null;
                foreach (var group in result)
                    if (group.Card.cardId == card.cardId && group.Card.purifyNum == card.purifyNum
                        && group.Card.isTemp == card.isTemp && group.Card.battleCost == card.battleCost)
                    { found = group; break; }
                if (found == null) result.Add(new HandCardGroup { Card = card, Count = 1 });
                else found.Count++;
            }
            return result;
        }
        public static string Signature(PlayerHand hand, int unknownTailCount = 0)
        {
            string suffix = unknownTailCount > 0 ? "|u:" + unknownTailCount : "";
            if (hand == null) return "waiting" + suffix;
            if (!hand.handKnown) return "unknown:" + hand.handReason + suffix;
            string value = "known";
            foreach (var group in Group(hand))
                value += "/" + group.Card.cardId + ":" + group.Card.purifyNum + ":" + group.Card.isTemp
                    + ":" + group.Card.battleCost + ":" + group.Count;
            return value + suffix;
        }
    }

    public static class StripAnimationMath
    {
        public static float Clamp01(float t) => t < 0f ? 0f : (t > 1f ? 1f : t);

        public static float Progress(long now, long startMs, int durationMs)
        {
            if (durationMs <= 0 || now <= startMs) return durationMs <= 0 ? 1f : 0f;
            return Clamp01((now - startMs) / (float)durationMs);
        }

        public static float EaseOutCubic(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        public static float EaseInOutCubic(float t)
        {
            t = Clamp01(t);
            if (t < 0.5f) return 4f * t * t * t;
            float k = -2f * t + 2f;
            return 1f - (k * k * k) * 0.5f;
        }

        public static float EaseOutBack(float t)
        {
            t = Clamp01(t);
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }

        public static float BreathingAlpha(long now, float minAlpha, float maxAlpha, float periodMs)
        {
            if (periodMs <= 0f) return maxAlpha;
            double phase = (now % (long)Math.Max(1f, periodMs)) / (double)periodMs * (Math.PI * 2.0);
            float wave = (float)(0.5 + 0.5 * Math.Sin(phase));
            return minAlpha + (maxAlpha - minAlpha) * wave;
        }

        public static string CardGroupKey(HandCard card)
        {
            if (card == null) return string.Empty;
            return card.cardId + ":" + card.purifyNum + ":" + (card.isTemp ? "1" : "0") + ":" + card.battleCost;
        }
    }

    public readonly struct CountBadgeSpec
    {
        public CountBadgeSpec(string text, float width, float height, int fontSize, float cornerRadius)
        {
            Text = text;
            Width = width;
            Height = height;
            FontSize = fontSize;
            CornerRadius = cornerRadius;
        }

        public string Text { get; }
        public float Width { get; }
        public float Height { get; }
        public int FontSize { get; }
        public float CornerRadius { get; }

        public static CountBadgeSpec Measure(int count, float cardWidth, float cardHeight)
        {
            string text = "×" + count;
            float maxHeight = Math.Max(12f, cardHeight);
            float height = Math.Min(maxHeight, Math.Max(15f, Math.Min(cardHeight * 0.42f, 22f)));
            int fontSize = Math.Max(10, Math.Min(16, (int)Math.Round(height * 0.68f)));
            float desiredWidth = Math.Max(height * 1.35f, fontSize * (0.95f + (text.Length - 1) * 0.65f) + 12f);
            float maxWidth = Math.Max(18f, cardWidth);
            float width = Math.Min(maxWidth, desiredWidth);
            while (fontSize > 9 && fontSize * (0.9f + (text.Length - 1) * 0.6f) + 8f > width)
            {
                fontSize--;
            }
            float cornerRadius = Math.Min(5f, Math.Min(width, height) * 0.28f);
            return new CountBadgeSpec(text, width, height, fontSize, cornerRadius);
        }
    }

    public enum BattleCardCostStyle
    {
        None = 0,
        Attack = 1,
        Defend = 2
    }

    public readonly struct CostBadgeSpec
    {
        public CostBadgeSpec(BattleCardCostStyle style, string text, float width, float height, int fontSize, float cornerRadius)
        {
            Style = style;
            Text = text;
            Width = width;
            Height = height;
            FontSize = fontSize;
            CornerRadius = cornerRadius;
        }

        public BattleCardCostStyle Style { get; }
        public string Text { get; }
        public float Width { get; }
        public float Height { get; }
        public int FontSize { get; }
        public float CornerRadius { get; }

        public static bool TryMeasure(BattleCardCostStyle style, int cost, float cardWidth, float cardHeight, out CostBadgeSpec spec)
        {
            if (style == BattleCardCostStyle.None)
            {
                spec = default;
                return false;
            }
            spec = Measure(style, cost, cardWidth, cardHeight);
            return true;
        }

        public static CostBadgeSpec Measure(BattleCardCostStyle style, int cost, float cardWidth, float cardHeight)
        {
            int clampedCost = Math.Max(0, cost);
            string text = clampedCost.ToString();
            float maxHeight = Math.Max(12f, cardHeight);
            float height = Math.Min(maxHeight, Math.Max(14f, Math.Min(cardHeight * 0.40f, 20f)));
            int fontSize = Math.Max(10, Math.Min(15, (int)Math.Round(height * 0.72f)));
            float desiredWidth = text.Length <= 1
                ? height
                : Math.Max(height, fontSize * (0.65f * text.Length) + 8f);
            float maxWidth = Math.Max(14f, Math.Min(cardWidth, cardWidth * 0.55f));
            float width = Math.Min(maxWidth, desiredWidth);
            while (fontSize > 9 && fontSize * (0.62f * text.Length) + 6f > width)
            {
                fontSize--;
            }
            float cornerRadius = Math.Min(5f, Math.Min(width, height) * 0.28f);
            return new CostBadgeSpec(style, text, width, height, fontSize, cornerRadius);
        }
    }

    public static class CardTextFormatter
    {
        static readonly Regex ImgTagRegex = new Regex("<img\\b[^>]*>", RegexOptions.IgnoreCase);
        static readonly Regex WidthAttrRegex = new Regex("\\bwidth\\s*=\\s*(['\"])(\\d+)\\1", RegexOptions.IgnoreCase);
        static readonly Regex HeightAttrRegex = new Regex("\\bheight\\s*=\\s*(['\"])(\\d+)\\1", RegexOptions.IgnoreCase);

        public static string FormatCardDescription(string rawDescription, Func<string, string> skillTextMatcher = null, int maxInlineImageSize = 20)
        {
            if (string.IsNullOrEmpty(rawDescription)) return string.Empty;
            string text = rawDescription;
            if (skillTextMatcher != null)
            {
                try
                {
                    string matched = skillTextMatcher(text);
                    if (matched != null) text = matched;
                }
                catch { }
            }
            text = ExpandTemplate(text);
            if (maxInlineImageSize > 0) text = ClampInlineImages(text, maxInlineImageSize);
            return text;
        }

        /// <summary>
        /// 拼装卡牌悬停提示的副标题（类型 / 费用 / 净化 / 临时牌）。
        /// 仅战斗牌（攻击、防御）具有战斗费用，效果/反击/诅咒/建筑等非战斗牌不展示“费用 0”。
        /// </summary>
        public static string FormatCardMeta(string typeName, BattleCardCostStyle costStyle, int cost, int purifyNum, bool isTemp)
        {
            var sb = new StringBuilder(32);
            if (!string.IsNullOrEmpty(typeName))
                AppendMetaPart(sb, typeName);
            if (costStyle != BattleCardCostStyle.None && cost >= 0)
                AppendMetaPart(sb, "费用 " + cost);
            if (purifyNum > 0)
                AppendMetaPart(sb, "净化 " + purifyNum);
            if (isTemp)
                AppendMetaPart(sb, "临时牌");
            return sb.ToString();
        }

        static void AppendMetaPart(StringBuilder sb, string part)
        {
            if (sb.Length > 0) sb.Append(" · ");
            sb.Append(part);
        }

        /// <summary>
        /// 按 FairyGUI GTextField.ParseTemplate 的语义展开 `{key=default}` 模板变量，
        /// 让未启用 templateVars 的富文本也能正确显示 `{damage=3}`、`{range=10}`、`{stack=4}` 及动态加色数值。
        /// </summary>
        public static string ExpandTemplate(string template)
        {
            if (string.IsNullOrEmpty(template) || template.IndexOf('{') < 0) return template ?? string.Empty;
            int pos = 0;
            int open;
            var sb = new StringBuilder(template.Length);
            while ((open = template.IndexOf('{', pos)) != -1)
            {
                if (open > 0 && template[open - 1] == '\\')
                {
                    sb.Append(template, pos, open - pos - 1);
                    sb.Append('{');
                    pos = open + 1;
                    continue;
                }
                sb.Append(template, pos, open - pos);
                pos = open;
                int close = template.IndexOf('}', pos);
                if (close == -1) break;
                if (close == pos + 1)
                {
                    sb.Append(template, pos, 2);
                    pos = close + 1;
                    continue;
                }
                string inner = template.Substring(pos + 1, close - pos - 1);
                int eq = inner.IndexOf('=');
                if (eq != -1)
                {
                    sb.Append(inner, eq + 1, inner.Length - eq - 1);
                }
                pos = close + 1;
            }
            if (pos < template.Length)
            {
                sb.Append(template, pos, template.Length - pos);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 按比例收缩卡牌描述中过大的内联 &lt;img width='...' height='...'&gt;（如高升炮 140x140 图标），
        /// 避免在窄悬停浮层中撑坏排版。
        /// </summary>
        public static string ClampInlineImages(string text, int maxDimension = 20)
        {
            if (string.IsNullOrEmpty(text) || maxDimension <= 0 || text.IndexOf("<img", StringComparison.OrdinalIgnoreCase) < 0)
                return text ?? string.Empty;

            return ImgTagRegex.Replace(text, match =>
            {
                string tag = match.Value;
                var wMatch = WidthAttrRegex.Match(tag);
                var hMatch = HeightAttrRegex.Match(tag);
                int w = 0, h = 0;
                bool hasW = wMatch.Success && int.TryParse(wMatch.Groups[2].Value, out w) && w > 0;
                bool hasH = hMatch.Success && int.TryParse(hMatch.Groups[2].Value, out h) && h > 0;
                if (!hasW && !hasH) return tag;

                int maxVal = Math.Max(hasW ? w : 0, hasH ? h : 0);
                if (maxVal <= maxDimension) return tag;

                float scale = maxDimension / (float)maxVal;
                if (hasW)
                {
                    int newW = Math.Max(1, (int)Math.Round(w * scale));
                    tag = WidthAttrRegex.Replace(tag, "width=" + wMatch.Groups[1].Value + newW + wMatch.Groups[1].Value, 1);
                }
                if (hasH)
                {
                    int newH = Math.Max(1, (int)Math.Round(h * scale));
                    tag = HeightAttrRegex.Replace(tag, "height=" + hMatch.Groups[1].Value + newH + hMatch.Groups[1].Value, 1);
                }
                return tag;
            });
        }
    }

    public static class CardArtResolver
    {
        /// <summary>
        /// 解析手牌条方形卡格应加载的静态贴图键：
        /// 异画卡（尤其是板砖/对怪板砖、激光/对怪激光等主体在 Spine 里的异画，以及竖版全图异画）
        /// 优先采用与游戏图鉴一致的道具合成缩略图（ItemInfoConfigure.ShowIcon / UT_Item_AltArt_*）；
        /// 仅在缺失道具图标时按安全顺序回退，避免把纯背景底图当成完整卡面展示。
        /// </summary>
        public static string ResolveUrl(
            bool isAltArtCard,
            bool isVideo,
            string viewKey,
            string cardFrontSpineKey,
            string altArtItemIcon,
            string defaultImage)
        {
            if (isAltArtCard)
            {
                if (!string.IsNullOrEmpty(altArtItemIcon))
                    return altArtItemIcon;
                if (!isVideo && string.IsNullOrEmpty(cardFrontSpineKey) && !string.IsNullOrEmpty(viewKey))
                    return viewKey;
                if (!string.IsNullOrEmpty(defaultImage))
                    return defaultImage;
                return !isVideo ? (viewKey ?? string.Empty) : string.Empty;
            }

            if (!isVideo && !string.IsNullOrEmpty(viewKey))
                return viewKey;
            return defaultImage ?? string.Empty;
        }
    }
}
