using System;
using System.Collections.Generic;
using FairyGUI;
using UI;
using Tools;
using UnityEngine;
using CesiumLoader.SDK.Logging;

namespace HandViewerMod
{
    internal sealed class HandViewerUi : IDisposable
    {
        sealed class StripComponent : GComponent
        {
            public StripComponent() { SetupOverflow(OverflowType.Hidden); }
        }
        sealed class TooltipSpec
        {
            public string Title;
            public Color AccentColor;
            public string Meta;
            public string Body;
        }
        sealed class CardAnimView
        {
            public GComponent Cell, Badge;
            public GGraph FlashOverlay, UnknownBg;
            public TooltipSpec Tooltip;
            public float TargetX, TargetY;
            public long EnterStartMs, FlashStartMs, BadgePopStartMs;
            public int EnterDelayMs, EnterDurationMs;
            public bool Hovered;
            public float HoverScale = 1f;
            public string GroupKey;
            public int Count;
        }
        sealed class Binding
        {
            public UIBattleInfo_Button_PlayerInfo Owner;
            public HandStripModel Model = new HandStripModel();
            public GComponent Button, Strip, Content, CardsLayer, StatusBadge;
            public GGraph StatusBg, BorderOverlay, CollapseBarBg, CollapseBarFill;
            public GTextField Arrow, StatusLabel;
            public TooltipSpec ButtonTooltip;
            public Color ButtonColor;
            public string CardsSignature, StatusSignature;
            public float Height, StripHeight, ContentWidth, Offset;
            public bool Anchored, Shown, HasCardCells;
            public Vector2 HeadTop, HeadBottom, StarRight;
            public string LastRenderError;
            public float PanelWidth, PanelHeight;
            public readonly List<CardAnimView> CardAnims = new List<CardAnimView>();
            public bool WasOpen, ButtonHovered, HasPreviousCards, HasStatusBadge, IsWarningState, IsOutdatedState;
            public long OpenAnimStartMs, ButtonClickAtMs, LastFrameMs;
            public float OpenAnimFrom, OpenAnimTo, OpenProgress, ArrowRotation, ArrowScale = 1f, TargetStripWidth = 1f;
            public int OpenAnimDurationMs;
        }
        readonly List<Binding> bindings = new List<Binding>();
        readonly HandQueryController query;
        GComponent tooltipBox;
        GGraph tooltipShadow, tooltipBg, tooltipAccent;
        GTextField tooltipTitle, tooltipMeta;
        GRichTextField tooltipBody;
        GObject tooltipTarget;
        float tooltipTargetY;
        long tooltipShowStartMs;
        string lastDiagnostic;
        long lastSampledAtMs;
        bool pollRequested;
        public string UnavailableReason { get; set; }
        public string RoomId { get; set; }
        public bool ConsumePollRequest()
        {
            if (!pollRequested) return false;
            pollRequested = false;
            return true;
        }
        readonly int handRows, autoCollapseSeconds;
        readonly bool autoExpandOnEnter;
        string autoExpandedRoom;
        public HandViewerUi(HandQueryController query, bool doubleRow, int autoCollapseSeconds, bool autoExpandOnEnter = false)
        { this.query = query; this.handRows = doubleRow ? 2 : 1; this.autoCollapseSeconds = autoCollapseSeconds;
          this.autoExpandOnEnter = autoExpandOnEnter; }
        public void Tick(long now)
        {
            foreach (var binding in bindings)
            {
                binding.Model.Tick(now);
                if (!binding.Model.Open)
                {
                    binding.Model.SetHovered(false, now);
                }
                SyncOpenTransition(binding, now);
                AnimateBinding(binding, now);
            }
            UpdateTooltipAnimation(now);
            UpdateViewing(now);
        }
        void UpdateViewing(long now)
        {
            bool visible = false;
            foreach (var binding in bindings)
            {
                // The expanded strip is what the player sees: follow it instead of the
                // triangle handle so a visible strip can never report "collapsed".
                if (!binding.Model.Open || binding.Strip == null || binding.Strip.isDisposed || !binding.Strip.onStage) continue;
                bool shown = true;
                for (GObject node = binding.Strip; node != null; node = node.parent)
                    if (!node.visible || node.scaleX == 0 || node.scaleY == 0) { shown = false; break; }
                if (shown) { visible = true; break; }
            }
            query.SetViewing(visible, now);
        }
        void Diagnose(string message)
        {
            if (lastDiagnostic == message) return;
            lastDiagnostic = message; SdkLog.Info("HandViewer", "[hud] " + message);
        }
        static GTextField Text(string text, float width, float height, int size)
        {
            var label = new GTextField { text = text, touchable = false };
            label.SetSize(width, height);
            label.textFormat.size = size; label.textFormat.color = Color.white;
            label.textFormat = label.textFormat;
            return label;
        }
        /// <summary>
        /// 框内文字: 固定尺寸 + 自动折行 + 自动缩字号, 保证文字不会溢出边框。
        /// (FairyGUI 的 GTextField 默认 autoSize = Both 且不换行, 直接放文字会撑出边框。)
        /// </summary>
        static GTextField TextInBox(string text, float width, float height, int size, int minSize = 10,
            AlignType align = AlignType.Left)
        {
            var layout = StatusTextLayout.Fit(text, width, height, size, minSize);
            var label = new GTextField { touchable = false };
            label.autoSize = AutoSizeType.None; // 固定尺寸: 由 StatusTextLayout 负责折行与字号
            label.SetSize(width, height);
            label.text = layout.Text;
            label.align = align;
            label.verticalAlign = VertAlignType.Middle;
            label.textFormat.size = layout.FontSize;
            label.textFormat.color = Color.white;
            label.textFormat = label.textFormat;
            return label;
        }
        public void Poll(long now)
        {
            var root = GRoot.inst;
            var panel = Find(root, 0);
            var container = panel?.com_BattlePlayer?.com_Container;
            if (container == null)
            {
                HideTooltip();
                foreach (var binding in bindings) { binding.Button.visible = false; binding.Strip.visible = false; }
                Diagnose("等待主 HUD 玩家容器"); return;
            }
            var owners = new[] { container.com_Player_1, container.com_Player_2, container.com_Player_3, container.com_Player_4 };
            bool rebuild = bindings.Count != owners.Length;
            if (!rebuild)
                for (int i = 0; i < owners.Length; i++)
                    if (!ReferenceEquals(bindings[i].Owner, owners[i]) || bindings[i].Button.isDisposed
                        || bindings[i].Button.parent != panel) rebuild = true;
            if (rebuild)
            {
                var opened = new Dictionary<long, HandStripModel>();
                foreach (var binding in bindings) if (binding.Model.Open) opened[binding.Model.PlayerId] = binding.Model;
                ClearBindings();
                var colors = new[] { new Color(0.9f, 0.18f, 0.2f), new Color(0.18f, 0.75f, 0.3f),
                    new Color(0.15f, 0.4f, 0.95f), new Color(1f, 0.82f, 0.12f) };
                for (int slot = 0; slot < owners.Length; slot++)
                {
                    var owner = owners[slot];
                    if (owner == null) continue;
                    var binding = new Binding { Owner = owner, ButtonColor = colors[slot] };
                    binding.Model.Bind(owner.PlayerData?.player.Id ?? 0);
                    if (opened.TryGetValue(binding.Model.PlayerId, out var previous)) binding.Model = previous;
                    binding.WasOpen = binding.Model.Open;
                    binding.OpenProgress = binding.Model.Open ? 1f : 0f;
                    binding.OpenAnimFrom = binding.OpenProgress;
                    binding.OpenAnimTo = binding.OpenProgress;
                    binding.ArrowRotation = binding.Model.Open ? 90f : 0f;
                    binding.LastFrameMs = now;
                    binding.Button = new GComponent { opaque = true }; binding.Button.SetSize(28, 32);
                    binding.Arrow = Text(">", 28, 32, 26);
                    binding.Arrow.stroke = 2;
                    binding.Arrow.strokeColor = Color.black;
                    binding.Arrow.textFormat.bold = true;
                    binding.Arrow.autoSize = AutoSizeType.None;
                    binding.Arrow.align = AlignType.Center; binding.Arrow.verticalAlign = VertAlignType.Middle;
                    binding.Arrow.SetPivot(0.5f, 0.5f, false);
                    binding.Button.AddChild(binding.Arrow);
                    binding.Strip = new StripComponent { opaque = true };
                    binding.Content = new GComponent();
                    binding.CardsLayer = new GComponent();
                    binding.Content.AddChild(binding.CardsLayer);
                    binding.Strip.AddChild(binding.Content);
                    binding.BorderOverlay = new GGraph { touchable = false, visible = false };
                    binding.Strip.AddChild(binding.BorderOverlay);
                    binding.StatusBadge = new GComponent { touchable = false, visible = false };
                    binding.StatusBg = new GGraph { touchable = false };
                    binding.StatusLabel = new GTextField { touchable = false, autoSize = AutoSizeType.None };
                    binding.StatusBadge.AddChild(binding.StatusBg);
                    binding.StatusBadge.AddChild(binding.StatusLabel);
                    binding.Strip.AddChild(binding.StatusBadge);
                    binding.CollapseBarBg = new GGraph { touchable = false, visible = false };
                    binding.CollapseBarBg.DrawRect(1f, 2.5f, 0, Color.clear, new Color(0f, 0f, 0f, 0.45f));
                    binding.CollapseBarFill = new GGraph { touchable = false, visible = false };
                    binding.CollapseBarFill.DrawRect(1f, 2.5f, 0, Color.clear, Color.white);
                    binding.Strip.AddChild(binding.CollapseBarBg);
                    binding.Strip.AddChild(binding.CollapseBarFill);
                    binding.Button.onRollOver.Add(_ =>
                    {
                        binding.ButtonHovered = true;
                        if (binding.ButtonTooltip != null)
                            ShowTooltip(binding.Button, binding.ButtonTooltip, DateTime.UtcNow.Ticks / 10000);
                    });
                    binding.Button.onRollOut.Add(_ =>
                    {
                        binding.ButtonHovered = false;
                        HideTooltipIf(binding.Button);
                    });
                    binding.Button.onClick.Add(context =>
                    {
                        context.StopPropagation();
                        long clickNow = DateTime.UtcNow.Ticks / 10000;
                        bool opened = binding.Model.Toggle(clickNow, autoCollapseSeconds);
                        SdkLog.Info("HandViewer", "[hud] 三角点击: slot=" + bindings.IndexOf(binding) + " open=" + opened);
                        binding.ButtonClickAtMs = clickNow;
                        if (!opened)
                        {
                            binding.Model.SetHovered(false, clickNow);
                            HideTooltipForBinding(binding);
                        }
                        if (opened) pollRequested = true;
                        SyncOpenTransition(binding, clickNow);
                        AnimateBinding(binding, clickNow);
                        UpdateViewing(clickNow);
                        if (opened && string.IsNullOrEmpty(UnavailableReason)) query.Refresh(clickNow);
                    });
                    binding.Strip.onClick.Add(context => context.StopPropagation());
                    binding.Strip.onRollOver.Add(_ => binding.Model.SetHovered(true, DateTime.UtcNow.Ticks / 10000));
                    binding.Strip.onRollOut.Add(_ => binding.Model.SetHovered(false, DateTime.UtcNow.Ticks / 10000));
                    binding.Strip.AddEventListener("onMouseWheel", context =>
                    {
                        context.StopPropagation();
                        binding.Offset = Math.Max(0, Math.Min(Math.Max(0, binding.ContentWidth - binding.Strip.width),
                            binding.Offset + context.inputEvent.mouseWheelDelta * -48));
                        binding.Content.x = -binding.Offset;
                    });
                    panel.AddChild(binding.Button); panel.AddChild(binding.Strip); bindings.Add(binding);
                }
            }
            if (query.LastSampledAtMs > 0 && query.LastSampledAtMs != lastSampledAtMs)
            {
                lastSampledAtMs = query.LastSampledAtMs;
                foreach (var binding in bindings)
                    if (binding.Model.Open) binding.Model.ExtendCollapseOnSample(now);
            }
            bool hudVisible = panel.visible && panel.scaleX != 0 && panel.scaleY != 0
                && panel.com_BattlePlayer.visible && panel.com_BattlePlayer.scaleX != 0
                && panel.com_BattlePlayer.scaleY != 0 && panel.com_BattlePlayer.touchableAll;
            // 进入对局自动展开他人手牌（不含自己），每局只展开一次：
            // 配置了自动收回时展示 30 秒后自动收回，未配置时不自动收回。
            if (autoExpandOnEnter && hudVisible && !string.IsNullOrEmpty(RoomId) && RoomId != autoExpandedRoom)
            {
                long selfId = SelfId();
                if (selfId > 0)
                {
                    int seconds = HandStripModel.EntryCollapseSeconds(autoCollapseSeconds);
                    int opened = 0;
                    foreach (var binding in bindings)
                    {
                        long id = binding.Owner.PlayerData?.player.Id ?? 0;
                        if (binding.Model.PlayerId != id)
                        {
                            binding.Model.Bind(id);
                            ResetBindingVisualState(binding);
                        }
                        if (id == 0 || binding.Model.IsOwn(selfId) || IsSelfPlayer(id)) continue;
                        binding.Model.OpenForEntry(now, seconds);
                        opened++;
                    }
                    autoExpandedRoom = RoomId;
                    SdkLog.Info("HandViewer", "[hud] 进入对局自动展开他人手牌: room=" + RoomId + " opened=" + opened + " collapse=" + seconds + "秒");
                    if (opened > 0 && string.IsNullOrEmpty(UnavailableReason)) query.Refresh(now);
                }
            }
            bool expanded = false;
            foreach (var binding in bindings)
            {
                long id = binding.Owner.PlayerData?.player.Id ?? 0;
                if (binding.Model.PlayerId != id)
                {
                    binding.Model.Bind(id);
                    ResetBindingVisualState(binding);
                }
                var info = binding.Owner.com_player as UICom_PlayerInfo;
                bool visible = hudVisible && id != 0 && binding.Owner.visible && binding.Owner.scaleX != 0
                    && binding.Owner.scaleY != 0 && info?.com_Head != null && info.list_Level != null;
                binding.Shown = visible;
                binding.Button.visible = visible;
                if (!visible) binding.Model.SetHovered(false, now);
                SyncOpenTransition(binding, now);
                binding.Strip.visible = visible && (binding.Model.Open || binding.OpenProgress > 0.005f);
                if (visible && binding.Model.Open) expanded = true;
            }
            // Publish the whole-frame state before rendering: the placeholder text below reads
            // query.Status, so an expanded strip must never paint the status of a paused query.
            query.SetViewing(expanded, now);
            foreach (var binding in bindings)
            {
                if (!binding.Shown) continue;
                long id = binding.Model.PlayerId;
                var info = binding.Owner.com_player as UICom_PlayerInfo;
                var head = info.com_Head;
                // Capture child layout once: hover/selection animations must not reposition our controls.
                if (!binding.Anchored || binding.PanelWidth != panel.width || binding.PanelHeight != panel.height)
                {
                    binding.PanelWidth = panel.width; binding.PanelHeight = panel.height;
                    binding.HeadTop = panel.GlobalToLocal(head.LocalToGlobal(Vector2.zero));
                    binding.HeadBottom = panel.GlobalToLocal(head.LocalToGlobal(new Vector2(head.width, head.height)));
                    var stars = info.list_Level;
                    binding.StarRight = panel.GlobalToLocal(stars.LocalToGlobal(new Vector2(stars.width, 0)));
                    binding.Anchored = true;
                }
                var top = binding.HeadTop;
                var bottom = binding.HeadBottom;
                var starRight = binding.StarRight;
                float height = Math.Max(1, Math.Abs(bottom.y - top.y));
                float x = Math.Max(bottom.x, starRight.x) + 4;
                float buttonSize = height / 2;
                binding.Button.SetSize(buttonSize, buttonSize);
                binding.Arrow.SetSize(buttonSize, buttonSize);
                binding.Arrow.textFormat.size = Math.Max(12, (int)(buttonSize * 0.7f));
                binding.Button.SetXY(x, top.y + (height - buttonSize) / 2);
                binding.Strip.SetXY(x + buttonSize + 4, top.y);
                var screenRight = panel.GlobalToLocal(root.LocalToGlobal(new Vector2(root.width - 8, 0)));
                float available = Math.Max(1, screenRight.x - binding.Strip.x);
                PlayerHand hand = null;
                if (query.Snapshot != null)
                    foreach (var player in query.Snapshot.players) if (player.playerId == id.ToString()) { hand = player; break; }
                int? localHandCount = ReadLocalHandCount(binding.Owner);
                var display = HandStripModel.EvaluateDisplay(hand, localHandCount, query.IsStale, query.Running,
                    query.HasError, query.LastSampledAtMs, now);
                binding.Arrow.textFormat.color = binding.ButtonColor;
                binding.Arrow.textFormat = binding.Arrow.textFormat;
                binding.Arrow.alpha = binding.Model.Open && display.Outdated ? 0.72f : 1.0f;
                string countSummary = localHandCount.HasValue && hand != null && hand.handKnown
                    ? "手牌：实时 " + localHandCount.Value + " 张 / 快照 " + hand.cards.Count + " 张"
                    : localHandCount.HasValue ? "实时手牌：" + localHandCount.Value + " 张" : "手牌预览";
                binding.ButtonTooltip = new TooltipSpec
                {
                    Title = binding.Model.Open ? "收起手牌" : "展开手牌",
                    AccentColor = binding.ButtonColor,
                    Meta = query.Status + " · 采样 " + display.AgeText,
                    Body = countSummary + "\n悬停牌面可查看完整卡牌说明 · 滚轮横向浏览"
                };
                if (tooltipTarget == binding.Button && tooltipBox != null && tooltipBox.visible)
                {
                    ApplyTooltipContent(binding.ButtonTooltip);
                    PositionTooltip(binding.Button);
                }
                if (binding.Model.Open)
                {
                    string countHint = hand == null && string.IsNullOrEmpty(UnavailableReason)
                        && localHandCount.HasValue && localHandCount.Value > 0 ? "|c:" + localHandCount.Value : "";
                    string cardsSignature = HandStripModel.Signature(hand, display.UnknownTailCount)
                        + "/" + UnavailableReason + (hand == null ? "/" + query.Status + countHint : "");
                    if (cardsSignature != binding.CardsSignature || binding.Height != height)
                    {
                        RenderCards(binding, hand, display.UnknownTailCount, localHandCount, height, available, now);
                        binding.CardsSignature = cardsSignature;
                    }
                    float stripWidth = Math.Min(available, binding.ContentWidth);
                    float stripHeight = binding.StripHeight > 0f ? binding.StripHeight : height;
                    binding.TargetStripWidth = stripWidth;
                    binding.Offset = Math.Min(binding.Offset, Math.Max(0, binding.ContentWidth - stripWidth));
                    float animatedWidth = Math.Max(1f, stripWidth * binding.OpenProgress);
                    binding.Strip.SetSize(animatedWidth, stripHeight);
                    binding.Content.x = -binding.Offset - (1f - binding.OpenProgress) * 14f;
                    string statusSignature = (binding.HasCardCells ? "1" : "0") + "/" + display.Outdated + "/"
                        + display.IsWarning + "/" + query.HasError + "/" + display.BadgeText + "/"
                        + stripWidth.ToString("0") + "/" + stripHeight.ToString("0");
                    if (statusSignature != binding.StatusSignature)
                    {
                        RenderStatusOverlay(binding, display, query.HasError, stripWidth, stripHeight);
                        binding.StatusSignature = statusSignature;
                    }
                }
            }
            Diagnose("已挂载升星右侧三角入口与四人独立手牌条");
        }
        static int? ReadLocalHandCount(UIBattleInfo_Button_PlayerInfo owner)
        {
            try
            {
                var container = owner?.PlayerData?.cardContainer;
                return container != null ? container.CardCount : (int?)null;
            }
            catch { return null; }
        }
        void RenderCards(Binding binding, PlayerHand hand, int unknownTailCount, int? localHandCount, float height, float available, long now)
        {
            var prevCounts = new Dictionary<string, int>();
            bool hadPreviousCards = binding.HasPreviousCards;
            foreach (var prev in binding.CardAnims)
                if (!string.IsNullOrEmpty(prev.GroupKey)) prevCounts[prev.GroupKey] = prev.Count;
            binding.CardAnims.Clear();
            binding.CardsLayer.RemoveChildren(0, -1, true);
            binding.Height = height; binding.Offset = 0;
            var groups = HandStripModel.Group(hand);
            int unknownSlots = unknownTailCount > 0 ? 1 : 0;
            int totalCells = groups.Count + unknownSlots;
            binding.HasCardCells = totalCells > 0;
            if (totalCells == 0)
            {
                binding.HasPreviousCards = false;
                binding.StripHeight = height;
                string text;
                if (hand == null)
                {
                    text = UnavailableReason ?? query.Status;
                    if (string.IsNullOrEmpty(UnavailableReason) && localHandCount.HasValue && localHandCount.Value > 0)
                        text += "（手牌 " + localHandCount.Value + " 张）";
                }
                else text = !hand.handKnown ? "手牌未知" : "空手牌（0）";
                bool wide = hand == null || !string.IsNullOrEmpty(UnavailableReason);
                // 状态文案可能很长: 盒子最多铺到可用宽度, 再由 TextInBox 折行缩字号, 不让文字撑出边框。
                float width = wide ? Math.Min(520f, Math.Max(160f, available)) : 150f;
                width = Math.Max(60f, Math.Min(width, available));
                var bg = new GGraph(); bg.SetSize(width, height);
                bg.DrawRect(width, height, 1, Color.white, new Color(0.04f, 0.06f, 0.1f, 0.92f));
                bg.touchable = false; binding.CardsLayer.AddChild(bg);
                var placeholder = TextInBox(text, width - 10, height - 4, 18, 10);
                placeholder.x = 5; placeholder.y = 2;
                binding.CardsLayer.AddChild(placeholder); binding.ContentWidth = width;
                binding.CardsLayer.SetSize(width, height);
                binding.Content.SetSize(width, height); return;
            }
            binding.HasPreviousCards = true;
            const float rowGap = 3;
            const float columnGap = 4;
            float cardHeight = handRows == 1
                ? Math.Max(1f, height * 0.68f)
                : Math.Max(1f, (height - rowGap) / 2f);
            float stripHeight = handRows == 1 ? cardHeight : height;
            binding.StripHeight = stripHeight;
            int cardsPerRow = HandStripModel.CardsPerRow(totalCells, handRows == 2);
            float x = 0, maxWidth = 0;
            for (int index = 0; index < totalCells; index++)
            {
                if (index % cardsPerRow == 0) x = 0;
                float y = (index / cardsPerRow) * (cardHeight + rowGap);
                var cell = new GComponent { opaque = true };
                cell.SetPivot(0.5f, 0.5f, false);
                float width = cardHeight;
                int count = 1;
                string groupKey = "?";
                GGraph unknownBg = null;
                TooltipSpec cardTooltip = null;
                CardType cardType = CardType.None;
                int displayCost = -1;
                if (index < groups.Count)
                {
                    var group = groups[index];
                    var data = group.Card;
                    count = group.Count;
                    groupKey = StripAnimationMath.CardGroupKey(data);
                    try
                    {
                        var config = StaticConfigure.Card.InfoDict[data.cardId];
                        cardType = config.CardType;
                        var view = config.GetBattlePlayerCardView(binding.Model.PlayerId);
                        string artUrl = ResolveCardArtUrl(config, view);

                        var artClip = new StripComponent { touchable = false };
                        artClip.SetSize(width, cardHeight);
                        var image = new TextureLoader
                        {
                            touchable = false,
                            fill = FillType.ScaleNoBorder,
                            align = AlignType.Center,
                            verticalAlign = VertAlignType.Middle,
                            url = artUrl
                        };
                        image.SetSize(width, cardHeight);
                        artClip.AddChild(image);
                        cell.AddChild(artClip);

                        var name = config.NameID.GetLocal(UIStringType.Card);
                        var description = config.DescId.GetLocal(UIStringType.Card);
                        var handData = new GameLogic.HandCardData(data.cardId, data.cardUid, data.purifyNum, data.isTemp, data.battleCost);
                        displayCost = handData.BattleCost;
                        if (GameLogic.GameLogicManager.inst.card.cardActions.TryGetValue(data.cardId, out var action))
                        {
                            try
                            {
                                string dynamicDesc = action.CardDescription(binding.Model.PlayerId, handData);
                                if (!string.IsNullOrEmpty(dynamicDesc)) description = dynamicDesc;
                            }
                            catch { }
                            try
                            {
                                int dynamicCost = action.GetCostValue(binding.Model.PlayerId, handData);
                                if (dynamicCost >= 0) displayCost = dynamicCost;
                            }
                            catch { }
                        }
                        cardTooltip = BuildCardTooltip(name, group.Count, displayCost, data.purifyNum, data.isTemp, config.CardType, description);
                    }
                    catch (Exception ex)
                    {
                        cardType = CardType.None;
                        displayCost = -1;
                        string error = ex.GetType().Name + ": " + ex.Message;
                        if (binding.LastRenderError != error)
                        {
                            binding.LastRenderError = error;
                            SdkLog.Warn("HandViewer", "[card] 卡图失败 id=" + data.cardId + " " + error);
                        }
                        cell.RemoveChildren(0, -1, true);
                        cell.AddChild(TextInBox("?", width, cardHeight, 12, 8, AlignType.Center));
                        cardTooltip = new TooltipSpec
                        {
                            Title = "卡牌 #" + data.cardId + (group.Count > 1 ? " ×" + group.Count : ""),
                            AccentColor = new Color(1f, 0.72f, 0.28f, 1f),
                            Meta = CardTextFormatter.FormatCardMeta(
                                string.Empty,
                                data.battleCost > 0 ? BattleCardCostStyle.Attack : BattleCardCostStyle.None,
                                data.battleCost,
                                data.purifyNum,
                                data.isTemp),
                            Body = "卡图加载失败: " + error
                        };
                    }
                }
                else
                {
                    count = unknownTailCount;
                    unknownBg = new GGraph { touchable = false };
                    unknownBg.SetSize(width, cardHeight);
                    unknownBg.DrawRect(width, cardHeight, 0, Color.clear, new Color(0.08f, 0.11f, 0.18f, 0.86f));
                    cell.AddChild(unknownBg);
                    var mark = TextInBox("?", Math.Max(8f, width - 2f), Math.Max(8f, cardHeight - 2f), 16, 8, AlignType.Center);
                    mark.SetXY(1f, 1f);
                    cell.AddChild(mark);
                    cardTooltip = new TooltipSpec
                    {
                        Title = "未知新增手牌",
                        AccentColor = new Color(1f, 0.72f, 0.28f, 1f),
                        Meta = "数量 +" + unknownTailCount,
                        Body = "对方新增 " + unknownTailCount + " 张手牌，等待最新观战快照同步。"
                    };
                }
                cell.SetSize(width, cardHeight); cell.SetXY(x, y);
                int prevCount = 0;
                bool hasPrev = hadPreviousCards && prevCounts.TryGetValue(groupKey, out prevCount);
                bool initialReveal = !hadPreviousCards;
                bool isNew = hadPreviousCards && !hasPrev;
                bool countIncreased = hasPrev && count > prevCount;

                GGraph flashOverlay = null;
                if (isNew || countIncreased)
                {
                    flashOverlay = new GGraph { touchable = false };
                    flashOverlay.SetSize(width, cardHeight);
                    Color flashColor = isNew
                        ? new Color(0.35f, 0.90f, 1.0f, 0.90f)
                        : new Color(1.0f, 0.84f, 0.24f, 0.90f);
                    flashOverlay.DrawRect(width, cardHeight, 0, Color.clear, new Color(flashColor.r, flashColor.g, flashColor.b, 0.36f));
                    cell.AddChild(flashOverlay);
                }

                GComponent costBadge = null;
                var costStyle = GetCostBadgeStyle(cardType);
                if (costStyle != BattleCardCostStyle.None && displayCost >= 0)
                {
                    costBadge = CreateCostBadge(costStyle, displayCost, width, cardHeight);
                    cell.AddChild(costBadge);
                }

                GComponent badge = null;
                if (count > 1)
                {
                    float reservedLeft = costBadge != null ? costBadge.width + 1f : 0f;
                    badge = CreateCountBadge(count, width, cardHeight, reservedLeft);
                    cell.AddChild(badge);
                }

                int enterDelay = initialReveal ? Math.Min(index * 26, 220) : 0;
                int enterDuration = (initialReveal || isNew) ? 200 : 0;
                var anim = new CardAnimView
                {
                    Cell = cell,
                    Badge = badge,
                    FlashOverlay = flashOverlay,
                    UnknownBg = unknownBg,
                    Tooltip = cardTooltip,
                    TargetX = x,
                    TargetY = y,
                    GroupKey = groupKey,
                    Count = count,
                    EnterStartMs = now,
                    EnterDelayMs = enterDelay,
                    EnterDurationMs = enterDuration,
                    FlashStartMs = (isNew || countIncreased) ? now : 0,
                    BadgePopStartMs = badge != null && (initialReveal || isNew || countIncreased)
                        ? now + (initialReveal ? enterDelay + 70 : 0)
                        : 0
                };
                if (enterDuration > 0)
                {
                    cell.alpha = 0f;
                    cell.SetScale(0.82f, 0.82f);
                    cell.SetXY(x, y + 8f);
                }
                cell.onRollOver.Add(_ =>
                {
                    anim.Hovered = true;
                    if (!binding.CardsLayer.isDisposed && cell.parent == binding.CardsLayer)
                        binding.CardsLayer.SetChildIndex(cell, binding.CardsLayer.numChildren - 1);
                    if (anim.Tooltip != null)
                        ShowTooltip(cell, anim.Tooltip, DateTime.UtcNow.Ticks / 10000);
                });
                cell.onRollOut.Add(_ =>
                {
                    anim.Hovered = false;
                    HideTooltipIf(cell);
                });
                binding.CardAnims.Add(anim);
                binding.CardsLayer.AddChild(cell);
                maxWidth = Math.Max(maxWidth, x + width);
                x += width + columnGap;
            }
            binding.ContentWidth = Math.Max(1, maxWidth);
            binding.CardsLayer.SetSize(binding.ContentWidth, stripHeight);
            binding.Content.SetSize(binding.ContentWidth, stripHeight);
        }
        static string ResolveCardArtUrl(CardInfoConfigure config, CardView view)
        {
            string defaultImage = config?.GetImage();
            if (view == null) return defaultImage ?? string.Empty;

            string altArtItemIcon = null;
            if (view.IsAltArtCard && view.AltArtCardId > 0)
            {
                try
                {
                    if (StaticConfigure.Item?.InfoDict != null
                        && StaticConfigure.Item.InfoDict.TryGetValue(view.AltArtCardId, out var itemConfig)
                        && itemConfig != null)
                    {
                        altArtItemIcon = itemConfig.ShowIcon;
                    }
                }
                catch { }
            }

            return CardArtResolver.ResolveUrl(
                view.IsAltArtCard,
                view.IsVideo,
                view.Key,
                view.CardFrontSpineKey,
                altArtItemIcon,
                defaultImage);
        }
        static BattleCardCostStyle GetCostBadgeStyle(CardType cardType)
        {
            switch (cardType)
            {
                case CardType.Attack: return BattleCardCostStyle.Attack;
                case CardType.Defend: return BattleCardCostStyle.Defend;
                default: return BattleCardCostStyle.None;
            }
        }
        static GComponent CreateCostBadge(BattleCardCostStyle style, int cost, float cardWidth, float cardHeight)
        {
            var spec = CostBadgeSpec.Measure(style, cost, cardWidth, cardHeight);
            var costLabel = new GTextField { touchable = false };
            costLabel.autoSize = AutoSizeType.Both;
            costLabel.singleLine = true;
            costLabel.stroke = 2f;
            costLabel.strokeColor = style == BattleCardCostStyle.Defend
                ? new Color(0.02f, 0.08f, 0.20f, 1f)
                : new Color(0.16f, 0.02f, 0.02f, 1f);
            costLabel.textFormat.bold = true;
            costLabel.textFormat.size = spec.FontSize;
            costLabel.textFormat.color = Color.white;
            costLabel.textFormat = costLabel.textFormat;
            costLabel.text = spec.Text;

            float maxBadgeW = Math.Max(14f, Math.Min(cardWidth, cardWidth * 0.55f));
            float badgeW = Math.Min(maxBadgeW, Math.Max(spec.Width, costLabel.width + 5f));
            if (costLabel.width > badgeW - 3f)
            {
                costLabel.autoSize = AutoSizeType.Shrink;
                costLabel.width = Math.Max(8f, badgeW - 3f);
            }
            float badgeH = Math.Max(spec.Height, costLabel.height);
            float radius = Math.Min(5f, Math.Min(badgeW, badgeH) * 0.28f);

            var badge = new GComponent { touchable = false };
            badge.SetSize(badgeW, badgeH);
            badge.SetXY(0f, 0f);
            badge.SetPivot(0.5f, 0.5f, false);

            var shadow = new GGraph { touchable = false };
            shadow.SetSize(badgeW, badgeH);
            shadow.SetXY(1.5f, 1.5f);
            shadow.shape.DrawRoundRect(0f, Color.clear, new Color(0f, 0f, 0f, 0.58f), radius, radius, radius, radius);
            badge.AddChild(shadow);

            Color borderColor = style == BattleCardCostStyle.Defend
                ? new Color(0.76f, 0.92f, 1f, 0.98f)
                : new Color(1f, 0.80f, 0.78f, 0.98f);
            Color fillColor = style == BattleCardCostStyle.Defend
                ? new Color(0.10f, 0.50f, 0.94f, 0.96f)
                : new Color(0.86f, 0.16f, 0.18f, 0.96f);
            var bg = new GGraph { touchable = false };
            bg.SetSize(badgeW, badgeH);
            bg.shape.DrawRoundRect(1.5f, borderColor, fillColor, radius, radius, radius, radius);
            badge.AddChild(bg);

            costLabel.SetXY((badgeW - costLabel.width) * 0.5f, (badgeH - costLabel.height) * 0.5f);
            badge.AddChild(costLabel);
            return badge;
        }
        static GComponent CreateCountBadge(int count, float cardWidth, float cardHeight, float reservedLeft = 0f)
        {
            var spec = CountBadgeSpec.Measure(count, cardWidth, cardHeight);
            var countLabel = new GTextField { touchable = false };
            countLabel.autoSize = AutoSizeType.Both;
            countLabel.singleLine = true;
            countLabel.stroke = 2f;
            countLabel.strokeColor = new Color(0.08f, 0.03f, 0.02f, 1f);
            countLabel.textFormat.bold = true;
            countLabel.textFormat.size = spec.FontSize;
            countLabel.textFormat.color = Color.white;
            countLabel.textFormat = countLabel.textFormat;
            countLabel.text = spec.Text;

            float maxBadgeW = Math.Max(22f, cardWidth);
            if (reservedLeft > 0f && cardWidth - reservedLeft >= 16f)
                maxBadgeW = cardWidth - reservedLeft;
            float desiredW = Math.Max(Math.Min(spec.Width, maxBadgeW), countLabel.width + 5f);
            float badgeW = Math.Min(maxBadgeW, reservedLeft > 0f ? desiredW : Math.Max(spec.Width, countLabel.width + 6f));
            if (countLabel.width > badgeW - 4f)
            {
                countLabel.autoSize = AutoSizeType.Shrink;
                countLabel.width = Math.Max(10f, badgeW - 4f);
            }
            float badgeH = Math.Max(spec.Height, countLabel.height);
            float radius = Math.Min(5f, Math.Min(badgeW, badgeH) * 0.28f);

            var badge = new GComponent { touchable = false };
            badge.SetSize(badgeW, badgeH);
            badge.SetXY(Math.Max(0f, cardWidth - badgeW), 0f);
            badge.SetPivot(0.5f, 0.5f, false);

            var shadow = new GGraph { touchable = false };
            shadow.SetSize(badgeW, badgeH);
            shadow.SetXY(1.5f, 1.5f);
            shadow.shape.DrawRoundRect(0f, Color.clear, new Color(0f, 0f, 0f, 0.58f), radius, radius, radius, radius);
            badge.AddChild(shadow);

            var bg = new GGraph { touchable = false };
            bg.SetSize(badgeW, badgeH);
            bg.shape.DrawRoundRect(1.5f, new Color(1f, 0.94f, 0.65f, 1f),
                new Color(0.95f, 0.40f, 0.08f, 0.98f), radius, radius, radius, radius);
            badge.AddChild(bg);

            countLabel.SetXY((badgeW - countLabel.width) * 0.5f, (badgeH - countLabel.height) * 0.5f);
            badge.AddChild(countLabel);
            return badge;
        }
        static void ResetBindingVisualState(Binding binding)
        {
            binding.CardsSignature = null;
            binding.StatusSignature = null;
            binding.HasPreviousCards = false;
            binding.HasStatusBadge = false;
            binding.IsWarningState = false;
            binding.IsOutdatedState = false;
            binding.CardAnims.Clear();
            binding.WasOpen = binding.Model.Open;
            binding.OpenProgress = binding.Model.Open ? 1f : 0f;
            binding.OpenAnimFrom = binding.OpenProgress;
            binding.OpenAnimTo = binding.OpenProgress;
        }
        static void SyncOpenTransition(Binding binding, long now)
        {
            if (binding.Model.Open == binding.WasOpen) return;
            binding.WasOpen = binding.Model.Open;
            binding.OpenAnimStartMs = now;
            binding.OpenAnimFrom = binding.OpenProgress;
            binding.OpenAnimTo = binding.Model.Open ? 1f : 0f;
            binding.OpenAnimDurationMs = binding.Model.Open ? 220 : 160;
            if (binding.Model.Open)
            {
                if (binding.Shown && binding.Strip != null && !binding.Strip.isDisposed)
                    binding.Strip.visible = true;
                RestartCardEntrance(binding, now);
            }
        }
        static void RestartCardEntrance(Binding binding, long now)
        {
            for (int i = 0; i < binding.CardAnims.Count; i++)
            {
                var anim = binding.CardAnims[i];
                anim.EnterStartMs = now;
                anim.EnterDelayMs = Math.Min(i * 26, 220);
                anim.EnterDurationMs = 200;
                if (anim.Badge != null) anim.BadgePopStartMs = now + anim.EnterDelayMs + 70;
                anim.Cell.alpha = 0f;
                anim.Cell.SetScale(0.82f, 0.82f);
                anim.Cell.SetXY(anim.TargetX, anim.TargetY + 8f);
            }
        }
        static void AnimateBinding(Binding binding, long now)
        {
            float dtMs = binding.LastFrameMs > 0 && now > binding.LastFrameMs
                ? Math.Min(100f, now - binding.LastFrameMs)
                : 16f;
            binding.LastFrameMs = now;

            if (binding.Arrow != null && !binding.Arrow.isDisposed)
            {
                float targetRot = binding.Model.Open ? 90f : 0f;
                float rotLerp = 1f - (float)Math.Exp(-dtMs / 45f);
                binding.ArrowRotation += (targetRot - binding.ArrowRotation) * rotLerp;
                if (Math.Abs(targetRot - binding.ArrowRotation) < 0.25f) binding.ArrowRotation = targetRot;
                binding.Arrow.rotation = binding.ArrowRotation;

                float baseScale = binding.ButtonHovered ? 1.15f : 1.0f;
                float scaleLerp = 1f - (float)Math.Exp(-dtMs / 50f);
                binding.ArrowScale += (baseScale - binding.ArrowScale) * scaleLerp;
                float clickBoost = 0f;
                if (binding.ButtonClickAtMs > 0)
                {
                    float cp = StripAnimationMath.Progress(now, binding.ButtonClickAtMs, 220);
                    if (cp >= 1f) binding.ButtonClickAtMs = 0;
                    else clickBoost = 0.22f * (1f - cp) * (float)Math.Sin(cp * Math.PI);
                }
                float finalArrowScale = binding.ArrowScale + clickBoost;
                binding.Arrow.SetScale(finalArrowScale, finalArrowScale);
            }

            if (binding.Strip == null || binding.Strip.isDisposed) return;

            float animT = StripAnimationMath.Progress(now, binding.OpenAnimStartMs, binding.OpenAnimDurationMs);
            float easedT = binding.OpenAnimTo > binding.OpenAnimFrom
                ? StripAnimationMath.EaseOutCubic(animT)
                : StripAnimationMath.EaseInOutCubic(animT);
            binding.OpenProgress = binding.OpenAnimFrom + (binding.OpenAnimTo - binding.OpenAnimFrom) * easedT;

            if (!binding.Shown)
            {
                binding.Strip.visible = false;
                binding.OpenProgress = binding.Model.Open ? 1f : 0f;
                return;
            }
            if (!binding.Model.Open && binding.OpenProgress <= 0.005f)
            {
                binding.OpenProgress = 0f;
                binding.Strip.visible = false;
                return;
            }

            binding.Strip.visible = true;
            float targetW = Math.Max(1f, binding.TargetStripWidth);
            float curW = Math.Max(1f, targetW * binding.OpenProgress);
            float h = binding.StripHeight > 0f ? binding.StripHeight : (binding.Height > 0f ? binding.Height : binding.Strip.height);
            binding.Strip.SetSize(curW, h);
            binding.Strip.alpha = Math.Min(1f, 0.12f + 0.88f * binding.OpenProgress);
            binding.Content.x = -binding.Offset - (1f - binding.OpenProgress) * 14f;

            if (binding.StatusBadge != null && !binding.StatusBadge.isDisposed)
            {
                binding.StatusBadge.visible = binding.HasStatusBadge && curW >= binding.StatusBadge.width + 6f;
                if (binding.StatusBadge.visible)
                    binding.StatusBadge.alpha = binding.IsOutdatedState
                        ? StripAnimationMath.BreathingAlpha(now, 0.78f, 1.0f, 1200f)
                        : 1.0f;
            }

            if (binding.BorderOverlay != null && !binding.BorderOverlay.isDisposed && binding.BorderOverlay.visible)
            {
                binding.BorderOverlay.alpha = binding.IsWarningState
                    ? StripAnimationMath.BreathingAlpha(now, 0.45f, 1.0f, 1100f)
                    : StripAnimationMath.BreathingAlpha(now, 0.35f, 0.85f, 1500f);
            }

            if (binding.CollapseBarBg != null && binding.CollapseBarFill != null)
            {
                float rem = binding.Model.CollapseProgressRemaining(now);
                binding.CollapseBarBg.visible = false;
                if (rem >= 0f && binding.HasCardCells && curW > 8f && h > 6f)
                {
                    const float barH = 2f;
                    float fillW = Math.Max(0f, curW * rem);
                    Color barColor = binding.Model.Hovered
                        ? new Color(1f, 0.82f, 0.25f, StripAnimationMath.BreathingAlpha(now, 0.65f, 1.0f, 900f))
                        : Color.Lerp(binding.ButtonColor, Color.white, 0.35f);
                    binding.CollapseBarFill.SetSize(Math.Max(1f, fillW), barH);
                    binding.CollapseBarFill.SetXY(0f, h - barH);
                    binding.CollapseBarFill.color = barColor;
                    binding.CollapseBarFill.visible = fillW > 0.5f;
                }
                else
                {
                    binding.CollapseBarFill.visible = false;
                }
            }

            float hoverLerp = 1f - (float)Math.Exp(-dtMs / 55f);
            for (int i = 0; i < binding.CardAnims.Count; i++)
            {
                var anim = binding.CardAnims[i];
                if (anim.Cell == null || anim.Cell.isDisposed) continue;

                float enterScale = 1f;
                float enterAlpha = 1f;
                float enterYOffset = 0f;
                if (anim.EnterDurationMs > 0)
                {
                    long elapsed = now - anim.EnterStartMs - anim.EnterDelayMs;
                    if (elapsed <= 0)
                    {
                        enterScale = 0.82f;
                        enterAlpha = 0f;
                        enterYOffset = 8f;
                    }
                    else if (elapsed < anim.EnterDurationMs)
                    {
                        float p = elapsed / (float)anim.EnterDurationMs;
                        float ease = StripAnimationMath.EaseOutBack(p);
                        float alphaEase = StripAnimationMath.EaseOutCubic(p);
                        enterScale = 0.82f + 0.18f * ease;
                        enterAlpha = alphaEase;
                        enterYOffset = (1f - alphaEase) * 8f;
                    }
                    else
                    {
                        anim.EnterDurationMs = 0;
                    }
                }

                float targetHoverScale = anim.Hovered ? 1.06f : 1.0f;
                anim.HoverScale += (targetHoverScale - anim.HoverScale) * hoverLerp;
                if (Math.Abs(targetHoverScale - anim.HoverScale) < 0.002f) anim.HoverScale = targetHoverScale;

                float finalScale = enterScale * anim.HoverScale;
                anim.Cell.SetScale(finalScale, finalScale);
                anim.Cell.alpha = enterAlpha;
                anim.Cell.SetXY(anim.TargetX, anim.TargetY + enterYOffset);

                if (anim.FlashOverlay != null && !anim.FlashOverlay.isDisposed && anim.FlashStartMs > 0)
                {
                    float fp = StripAnimationMath.Progress(now, anim.FlashStartMs, 520);
                    if (fp >= 1f)
                    {
                        anim.FlashOverlay.visible = false;
                        anim.FlashStartMs = 0;
                    }
                    else
                    {
                        anim.FlashOverlay.visible = true;
                        anim.FlashOverlay.alpha = (1f - StripAnimationMath.EaseOutCubic(fp)) * 0.70f;
                    }
                }

                if (anim.Badge != null && !anim.Badge.isDisposed && anim.BadgePopStartMs > 0)
                {
                    long badgeElapsed = now - anim.BadgePopStartMs;
                    if (badgeElapsed >= 0)
                    {
                        float bp = StripAnimationMath.Progress(now, anim.BadgePopStartMs, 360);
                        if (bp >= 1f)
                        {
                            anim.Badge.SetScale(1f, 1f);
                            anim.BadgePopStartMs = 0;
                        }
                        else
                        {
                            float pop = 1f + 0.55f * (1f - bp) * (float)Math.Sin(bp * Math.PI * 1.5);
                            float clampedPop = Math.Max(0.85f, pop);
                            anim.Badge.SetScale(clampedPop, clampedPop);
                        }
                    }
                }

                if (anim.UnknownBg != null && !anim.UnknownBg.isDisposed)
                {
                    anim.UnknownBg.alpha = StripAnimationMath.BreathingAlpha(now, 0.55f, 0.95f, 1000f);
                }
            }
        }
        static TooltipSpec BuildCardTooltip(string name, int count, int cost, int purifyNum, bool isTemp, CardType cardType, string rawDescription)
        {
            string typeName;
            Color accent;
            switch (cardType)
            {
                case CardType.Attack:
                    typeName = "攻击";
                    accent = new Color(1f, 0.45f, 0.42f, 1f);
                    break;
                case CardType.Defend:
                    typeName = "防御";
                    accent = new Color(0.38f, 0.78f, 1f, 1f);
                    break;
                case CardType.Effect:
                    typeName = "效果";
                    accent = new Color(0.60f, 0.92f, 0.46f, 1f);
                    break;
                case CardType.Counter:
                    typeName = "反击";
                    accent = new Color(0.78f, 0.56f, 1f, 1f);
                    break;
                case CardType.Curse:
                    typeName = "诅咒";
                    accent = new Color(0.86f, 0.42f, 0.72f, 1f);
                    break;
                case CardType.Build:
                    typeName = "建筑";
                    accent = new Color(0.95f, 0.76f, 0.36f, 1f);
                    break;
                default:
                    typeName = string.Empty;
                    accent = new Color(0.95f, 0.86f, 0.55f, 1f);
                    break;
            }
            string meta = CardTextFormatter.FormatCardMeta(typeName, GetCostBadgeStyle(cardType), cost, purifyNum, isTemp);

            string body = CardTextFormatter.FormatCardDescription(rawDescription, s => CommonUIManager.MatchSkillTextContent(s));

            return new TooltipSpec
            {
                Title = count > 1 ? name + "  ×" + count : name,
                AccentColor = accent,
                Meta = meta,
                Body = body
            };
        }
        void EnsureTooltip()
        {
            var root = GRoot.inst;
            if (root == null || root.isDisposed) return;
            if (tooltipBox != null && !tooltipBox.isDisposed && tooltipBox.parent == root) return;
            DisposeTooltip();

            tooltipBox = new GComponent { touchable = false, visible = false, sortingOrder = 90000 };
            tooltipShadow = new GGraph { touchable = false };
            tooltipBg = new GGraph { touchable = false };
            tooltipAccent = new GGraph { touchable = false };

            tooltipTitle = new GTextField { touchable = false, autoSize = AutoSizeType.None };
            tooltipTitle.textFormat.bold = true;
            tooltipTitle.textFormat.size = 18;
            tooltipTitle.textFormat.color = Color.white;
            tooltipTitle.textFormat = tooltipTitle.textFormat;

            tooltipMeta = new GTextField { touchable = false, autoSize = AutoSizeType.None };
            tooltipMeta.textFormat.size = 13;
            tooltipMeta.textFormat.color = new Color(0.72f, 0.78f, 0.90f, 1f);
            tooltipMeta.textFormat = tooltipMeta.textFormat;

            tooltipBody = new GRichTextField { touchable = false };
            tooltipBody.UBBEnabled = true;
            tooltipBody.autoSize = AutoSizeType.Height;
            tooltipBody.textFormat.size = 15;
            tooltipBody.textFormat.lineSpacing = 4;
            tooltipBody.textFormat.color = new Color(0.92f, 0.94f, 0.98f, 1f);
            tooltipBody.textFormat = tooltipBody.textFormat;

            tooltipBox.AddChild(tooltipShadow);
            tooltipBox.AddChild(tooltipBg);
            tooltipBox.AddChild(tooltipAccent);
            tooltipBox.AddChild(tooltipTitle);
            tooltipBox.AddChild(tooltipMeta);
            tooltipBox.AddChild(tooltipBody);
            root.AddChild(tooltipBox);
        }
        void ShowTooltip(GObject target, TooltipSpec spec, long now)
        {
            var root = GRoot.inst;
            if (target == null || spec == null || root == null || root.isDisposed) return;
            EnsureTooltip();
            if (tooltipBox == null || tooltipBox.isDisposed) return;

            tooltipTarget = target;
            tooltipShowStartMs = now;
            ApplyTooltipContent(spec);
            PositionTooltip(target);
            int topOrder = 90000;
            for (int i = 0; i < root.numChildren; i++)
            {
                var child = root.GetChildAt(i);
                if (child != null && child != tooltipBox && child.sortingOrder >= topOrder && child.sortingOrder < 990000)
                    topOrder = child.sortingOrder + 10;
            }
            tooltipBox.sortingOrder = topOrder;
            root.SetChildIndex(tooltipBox, root.numChildren - 1);
            tooltipBox.alpha = 0f;
            tooltipBox.visible = true;
        }
        void ApplyTooltipContent(TooltipSpec spec)
        {
            const float boxW = 286f;
            const float padX = 12f;
            const float padY = 10f;
            float innerW = boxW - padX * 2f;

            tooltipTitle.SetSize(innerW, 24f);
            tooltipTitle.SetXY(padX + 4f, padY);
            tooltipTitle.textFormat.color = spec.AccentColor;
            tooltipTitle.textFormat = tooltipTitle.textFormat;
            tooltipTitle.text = spec.Title ?? string.Empty;

            float y = padY + 24f;
            if (!string.IsNullOrEmpty(spec.Meta))
            {
                tooltipMeta.SetSize(innerW, 18f);
                tooltipMeta.SetXY(padX + 4f, y);
                tooltipMeta.text = spec.Meta;
                tooltipMeta.visible = true;
                y += 22f;
            }
            else
            {
                tooltipMeta.visible = false;
                y += 4f;
            }

            if (!string.IsNullOrEmpty(spec.Body))
            {
                tooltipBody.width = innerW - 4f;
                tooltipBody.SetXY(padX + 4f, y);
                tooltipBody.text = spec.Body;
                tooltipBody.visible = true;
                y += Math.Max(20f, tooltipBody.height) + padY;
            }
            else
            {
                tooltipBody.visible = false;
                y += padY - 2f;
            }

            float boxH = Math.Max(42f, y);
            const float radius = 8f;
            tooltipBox.SetSize(boxW, boxH);

            tooltipShadow.SetSize(boxW, boxH);
            tooltipShadow.SetXY(2f, 3f);
            tooltipShadow.shape.DrawRoundRect(0f, Color.clear, new Color(0f, 0f, 0f, 0.55f), radius, radius, radius, radius);

            tooltipBg.SetSize(boxW, boxH);
            tooltipBg.shape.DrawRoundRect(1f, new Color(1f, 1f, 1f, 0.22f), new Color(0.055f, 0.070f, 0.115f, 0.96f), radius, radius, radius, radius);

            tooltipAccent.SetSize(3f, Math.Max(12f, boxH - 16f));
            tooltipAccent.SetXY(5f, 8f);
            tooltipAccent.shape.DrawRoundRect(0f, Color.clear, spec.AccentColor, 1.5f, 1.5f, 1.5f, 1.5f);
        }
        void PositionTooltip(GObject target)
        {
            var root = GRoot.inst;
            if (tooltipBox == null || target == null || target.isDisposed || root == null || root.isDisposed) return;
            var topLeft = root.GlobalToLocal(target.LocalToGlobal(Vector2.zero));
            var bottomRight = root.GlobalToLocal(target.LocalToGlobal(new Vector2(target.width, target.height)));

            float maxW = root.width > 0f ? root.width : 1920f;
            float maxH = root.height > 0f ? root.height : 1080f;
            float x = bottomRight.x + 10f;
            if (x + tooltipBox.width > maxW - 8f)
                x = Math.Max(8f, topLeft.x - tooltipBox.width - 10f);
            float y = Math.Max(8f, Math.Min(maxH - tooltipBox.height - 8f, topLeft.y - 4f));
            tooltipTargetY = y;
            tooltipBox.SetXY(x, y);
        }
        void HideTooltipIf(GObject target)
        {
            if (tooltipTarget == target) HideTooltip();
        }
        void HideTooltipForBinding(Binding binding)
        {
            if (tooltipTarget == null) return;
            if (tooltipTarget == binding.Button) { HideTooltip(); return; }
            for (int i = 0; i < binding.CardAnims.Count; i++)
                if (binding.CardAnims[i].Cell == tooltipTarget) { HideTooltip(); return; }
        }
        void HideTooltip()
        {
            tooltipTarget = null;
            if (tooltipBox != null && !tooltipBox.isDisposed) tooltipBox.visible = false;
        }
        void UpdateTooltipAnimation(long now)
        {
            if (tooltipBox == null || tooltipBox.isDisposed || !tooltipBox.visible) return;
            if (tooltipTarget == null || tooltipTarget.isDisposed || !tooltipTarget.onStage)
            {
                HideTooltip();
                return;
            }
            for (GObject node = tooltipTarget; node != null; node = node.parent)
            {
                if (!node.visible || node.scaleX == 0f || node.scaleY == 0f)
                {
                    HideTooltip();
                    return;
                }
            }
            float p = StripAnimationMath.Progress(now, tooltipShowStartMs, 110);
            float eased = StripAnimationMath.EaseOutCubic(p);
            tooltipBox.alpha = eased;
            tooltipBox.y = tooltipTargetY + (1f - eased) * 5f;
        }
        void DisposeTooltip()
        {
            tooltipTarget = null;
            if (tooltipBox != null)
            {
                try { tooltipBox.RemoveFromParent(); tooltipBox.Dispose(); } catch { }
                tooltipBox = null;
            }
            tooltipShadow = null;
            tooltipBg = null;
            tooltipAccent = null;
            tooltipTitle = null;
            tooltipMeta = null;
            tooltipBody = null;
        }
        static void RenderStatusOverlay(Binding binding, HandDisplayState display, bool hasError, float stripWidth, float height)
        {
            binding.BorderOverlay.visible = false;
            if (!binding.HasCardCells)
            {
                binding.CardsLayer.alpha = 1.0f;
                binding.HasStatusBadge = false;
                binding.IsWarningState = false;
                binding.IsOutdatedState = false;
                binding.StatusBadge.visible = false;
                return;
            }
            binding.IsWarningState = display.IsWarning;
            binding.IsOutdatedState = display.Outdated;
            binding.CardsLayer.alpha = display.Outdated ? (hasError ? 0.56f : 0.68f) : 1.0f;
            if (string.IsNullOrEmpty(display.BadgeText))
            {
                binding.HasStatusBadge = false;
                binding.StatusBadge.visible = false;
                return;
            }
            float maxBadgeWidth = Math.Min(160f, Math.Max(20f, stripWidth - 4f));
            float badgeHeight = Math.Min(16f, Math.Max(12f, height - 2f));
            var layout = StatusTextLayout.Fit(display.BadgeText, Math.Max(12f, maxBadgeWidth - 8f), badgeHeight, 10, 8);
            float badgeWidth = Math.Min(maxBadgeWidth, Math.Max(20f, StatusTextLayout.Measure(layout.Text, layout.FontSize) + 10f));
            Color borderColor = display.IsWarning ? new Color(1f, 0.68f, 0.2f, 0.95f) : new Color(0.58f, 0.82f, 1f, 0.85f);
            Color fillColor = display.IsWarning ? new Color(0.28f, 0.12f, 0.04f, 0.92f) : new Color(0.05f, 0.08f, 0.14f, 0.88f);
            binding.StatusBg.SetSize(badgeWidth, badgeHeight);
            binding.StatusBg.DrawRect(badgeWidth, badgeHeight, 1, borderColor, fillColor);
            binding.StatusLabel.SetSize(badgeWidth - 4f, badgeHeight);
            binding.StatusLabel.SetXY(2f, 0f);
            binding.StatusLabel.text = layout.Text;
            binding.StatusLabel.align = AlignType.Center;
            binding.StatusLabel.verticalAlign = VertAlignType.Middle;
            binding.StatusLabel.textFormat.size = layout.FontSize;
            binding.StatusLabel.textFormat.color = Color.white;
            binding.StatusLabel.textFormat = binding.StatusLabel.textFormat;
            binding.StatusBadge.SetSize(badgeWidth, badgeHeight);
            binding.StatusBadge.SetXY(Math.Max(2f, stripWidth - badgeWidth - 2f), Math.Max(1f, height - badgeHeight - 4f));
            binding.HasStatusBadge = true;
            binding.StatusBadge.visible = true;
        }
        static UIBattleInfoPanel Find(GObject node, int depth)
        {
            if (node == null || depth > 12) return null;
            if (node is UIBattleInfoPanel panel) return panel;
            if (node is GComponent component)
                for (int i = 0; i < component.numChildren; i++) { var found = Find(component.GetChildAt(i), depth + 1); if (found != null) return found; }
            return null;
        }
        void ClearBindings()
        {
            DisposeTooltip();
            foreach (var binding in bindings)
            {
                try { binding.Button.RemoveFromParent(); binding.Button.Dispose(); } catch { }
                try { binding.Strip.RemoveFromParent(); binding.Strip.Dispose(); } catch { }
            }
            bindings.Clear();
        }
        static long SelfId()
        {
            try
            {
                var gm = GameLogic.GameLogicManager.inst;
                if (gm == null) return 0;
                try
                {
                    if (gm.account != null)
                    {
                        long id = gm.account.GetPlayerID();
                        if (id > 0) return id;
                    }
                }
                catch { }
                try
                {
                    var self = gm.battle != null ? gm.battle.GetSelfPlayerData() : null;
                    if (self != null && self.player != null) return self.player.Id;
                }
                catch { }
            }
            catch { }
            return 0;
        }
        static bool IsSelfPlayer(long id)
        {
            if (id == 0) return false;
            try
            {
                var gm = GameLogic.GameLogicManager.inst;
                if (gm != null && gm.account != null && gm.account.IsSelf(id)) return true;
            }
            catch { }
            return false;
        }
        public void Dispose() { ClearBindings(); query.SetViewing(false, DateTime.UtcNow.Ticks / 10000); }
    }
}
