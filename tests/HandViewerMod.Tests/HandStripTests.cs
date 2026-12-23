using Xunit;
using HandViewerMod;

public class HandStripTests
{
    [Fact]
    public void DifferentUidsOfSameCardAreGroupedInFirstAppearanceOrder()
    {
        var hand = new PlayerHand { handKnown = true };
        hand.cards.Add(new HandCard { cardId = 2, cardUid = 1 });
        hand.cards.Add(new HandCard { cardId = 3, cardUid = 2 });
        hand.cards.Add(new HandCard { cardId = 2, cardUid = 3 });
        var groups = HandStripModel.Group(hand);
        Assert.Equal(2, groups.Count); Assert.Equal(2, groups[0].Card.cardId);
        Assert.Equal(2, groups[0].Count); Assert.Equal(3, groups[1].Card.cardId);
    }
    [Fact]
    public void MeaningfulCardStatesAreNotMerged()
    {
        var hand = new PlayerHand { handKnown = true };
        hand.cards.Add(new HandCard { cardId = 2 });
        hand.cards.Add(new HandCard { cardId = 2, purifyNum = 1 });
        hand.cards.Add(new HandCard { cardId = 2, isTemp = true });
        hand.cards.Add(new HandCard { cardId = 2, battleCost = 1 });
        Assert.Equal(4, HandStripModel.Group(hand).Count);
    }
    [Fact]
    public void UnknownAndEmptyHaveDifferentSignatures()
    {
        Assert.NotEqual(HandStripModel.Signature(new PlayerHand()),
            HandStripModel.Signature(new PlayerHand { handKnown = true }));
        Assert.Empty(HandStripModel.Group(new PlayerHand { cards = { new HandCard() } }));
    }
    [Fact]
    public void OpeningRefreshesClosingDoesNotAndIdentityResets()
    {
        var model = new HandStripModel(); model.Bind(12);
        Assert.True(model.Toggle()); Assert.False(model.Toggle()); Assert.True(model.Toggle());
        model.Bind(12); Assert.True(model.Open);
        model.Bind(13); Assert.False(model.Open);
        model.Bind(0); Assert.False(model.Toggle());
    }
    [Theory]
    [InlineData(7, false, 7)]
    [InlineData(7, true, 4)]
    [InlineData(6, true, 3)]
    [InlineData(1, true, 1)]
    [InlineData(0, true, 1)]
    public void RowLayoutSupportsSingleAndDoubleRows(int count, bool doubleRow, int expected)
    {
        int columns = HandStripModel.CardsPerRow(count, doubleRow);
        Assert.Equal(expected, columns);
        if (count > 0) Assert.True((count - 1) / columns < (doubleRow ? 2 : 1));
    }
    [Fact]
    public void AutomaticallyCollapsesAtConfiguredDeadlineAndReopenRestartsTimer()
    {
        var model = new HandStripModel(); model.Bind(1);
        model.Toggle(100, 5); model.Tick(5099); Assert.True(model.Open);
        model.Tick(5100); Assert.False(model.Open);
        model.Toggle(6000, 5); model.Tick(10999); Assert.True(model.Open);
        model.Tick(11000); Assert.False(model.Open);
    }
    [Fact]
    public void ZeroSecondsKeepsHandOpenAndManualCloseClearsPreviousTimer()
    {
        var model = new HandStripModel(); model.Bind(1);
        model.Toggle(0, 5); model.Toggle(1000, 5); model.Toggle(2000, 0);
        model.Tick(long.MaxValue); Assert.True(model.Open);
        model.Bind(2); model.Toggle(0, 0); model.Tick(long.MaxValue); Assert.True(model.Open);
    }
    [Fact]
    public void CollapseDeadlinesAreIndependentForEachPlayer()
    {
        var first = new HandStripModel(); first.Bind(1); first.Toggle(0, 5);
        var second = new HandStripModel(); second.Bind(2); second.Toggle(2000, 5);
        first.Tick(5000); second.Tick(5000);
        Assert.False(first.Open); Assert.True(second.Open);
        second.Tick(7000); Assert.False(second.Open);
    }
    [Fact]
    public void FourPlayersStayIndependent()
    {
        var models = new HandStripModel[4];
        for (int i = 0; i < 4; i++) { models[i] = new HandStripModel(); models[i].Bind(i + 1); Assert.True(models[i].Toggle()); }
        models[1].Toggle();
        Assert.True(models[0].Open); Assert.False(models[1].Open); Assert.True(models[2].Open); Assert.True(models[3].Open);
    }
    [Fact]
    public void EntryCollapseFollowsAutoCollapseSetting()
    {
        Assert.Equal(HandStripModel.AutoExpandDisplaySeconds, HandStripModel.EntryCollapseSeconds(5));
        Assert.Equal(30, HandStripModel.AutoExpandDisplaySeconds);
        Assert.Equal(0, HandStripModel.EntryCollapseSeconds(0));
    }
    [Fact]
    public void AutoExpandedHandCollapsesAfterThirtySeconds()
    {
        var model = new HandStripModel(); model.Bind(2);
        model.OpenForEntry(1000, HandStripModel.EntryCollapseSeconds(5));
        Assert.True(model.Open);
        model.Tick(30999); Assert.True(model.Open);
        model.Tick(31000); Assert.False(model.Open);
    }
    [Fact]
    public void AutoExpandedHandStaysOpenWhenAutoCollapseDisabled()
    {
        var model = new HandStripModel(); model.Bind(2);
        model.OpenForEntry(0, HandStripModel.EntryCollapseSeconds(0));
        Assert.True(model.Open);
        model.Tick(long.MaxValue); Assert.True(model.Open);
    }
    [Fact]
    public void OpenForEntryIsIdempotentAndSkipsEmptyOwner()
    {
        var model = new HandStripModel(); model.Bind(0);
        model.OpenForEntry(0, 30); Assert.False(model.Open);
        model.Bind(3); model.OpenForEntry(0, 30); model.OpenForEntry(1000, 30);
        Assert.True(model.Open);
        model.Tick(30999); Assert.True(model.Open);
        model.Tick(31000); Assert.False(model.Open);
    }
    [Fact]
    public void OwnHandIsExcludedFromAutoExpand()
    {
        var self = new HandStripModel(); self.Bind(100);
        var other = new HandStripModel(); other.Bind(101);
        Assert.True(self.IsOwn(100)); Assert.False(other.IsOwn(100));
        Assert.False(self.IsOwn(0)); Assert.False(other.IsOwn(0));
    }
    [Fact]
    public void HoverPausesAutoCollapseAndResumesWithGracePeriod()
    {
        var model = new HandStripModel(); model.Bind(1);
        model.Toggle(0, 5);
        model.SetHovered(true, 4500);
        model.Tick(20000);
        Assert.True(model.Open);
        model.SetHovered(false, 20000);
        model.Tick(20999);
        Assert.True(model.Open);
        model.Tick(21000);
        Assert.False(model.Open);
    }
    [Fact]
    public void SampleArrivalExtendsCollapseDeadlineWhenConfigured()
    {
        var model = new HandStripModel(); model.Bind(1);
        model.Toggle(0, 5);
        model.ExtendCollapseOnSample(3000);
        model.Tick(7999);
        Assert.True(model.Open);
        model.Tick(8000);
        Assert.False(model.Open);

        var persistent = new HandStripModel(); persistent.Bind(2);
        persistent.Toggle(0, 0);
        persistent.ExtendCollapseOnSample(3000);
        persistent.Tick(long.MaxValue);
        Assert.True(persistent.Open);
    }
    [Fact]
    public void EvaluateDisplayTracksCountDiffStaleAndErrorStates()
    {
        var hand = new PlayerHand { handKnown = true, handCount = 2 };
        hand.cards.Add(new HandCard { cardId = 20001, cardUid = 1 });
        hand.cards.Add(new HandCard { cardId = 20002, cardUid = 2 });

        var fresh = HandStripModel.EvaluateDisplay(hand, 2, isStale: false, isRunning: false, hasError: false, 1000, 1500);
        Assert.False(fresh.Outdated);
        Assert.False(fresh.IsWarning);
        Assert.Equal(0, fresh.UnknownTailCount);
        Assert.Null(fresh.BadgeText);
        Assert.Equal("刚刚", fresh.AgeText);

        var drewMore = HandStripModel.EvaluateDisplay(hand, 4, isStale: true, isRunning: true, hasError: false, 1000, 5000);
        Assert.True(drewMore.Outdated);
        Assert.True(drewMore.IsWarning);
        Assert.Equal(2, drewMore.UnknownTailCount);
        Assert.Equal("同步中 +2", drewMore.BadgeText);
        Assert.Equal("4秒前", drewMore.AgeText);

        var played = HandStripModel.EvaluateDisplay(hand, 1, isStale: false, isRunning: false, hasError: false, 1000, 62000);
        Assert.True(played.Outdated);
        Assert.True(played.IsWarning);
        Assert.Equal(1, played.MissingFromLocalCount);
        Assert.Equal("已减少 -1", played.BadgeText);
        Assert.Equal("1分前", played.AgeText);

        var failed = HandStripModel.EvaluateDisplay(hand, 2, isStale: true, isRunning: false, hasError: true, 1000, 3000);
        Assert.True(failed.Outdated);
        Assert.True(failed.IsWarning);
        Assert.Equal("重试中", failed.BadgeText);
    }
    [Fact]
    public void UnknownTailCountChangesCardSignatureEvenWhenSnapshotIsEmpty()
    {
        var empty = new PlayerHand { handKnown = true, handCount = 0 };
        Assert.NotEqual(HandStripModel.Signature(empty, 0), HandStripModel.Signature(empty, 2));
    }
    [Fact]
    public void CollapseProgressRemainingTracksTimerAndHoverPause()
    {
        var model = new HandStripModel();
        model.Bind(1);
        Assert.Equal(-1f, model.CollapseProgressRemaining(0));

        model.Toggle(1000, 5);
        Assert.Equal(1f, model.CollapseProgressRemaining(1000), 3);
        Assert.Equal(0.5f, model.CollapseProgressRemaining(3500), 3);

        model.SetHovered(true, 3500);
        Assert.Equal(0.5f, model.CollapseProgressRemaining(10000), 3);

        model.SetHovered(false, 10000);
        Assert.Equal(0.5f, model.CollapseProgressRemaining(10000), 3);
        Assert.Equal(0f, model.CollapseProgressRemaining(12500), 3);
    }
    [Fact]
    public void AnimationCurvesAndCountBadgeSpecStayBoundedAndLegible()
    {
        Assert.Equal(0f, StripAnimationMath.EaseOutCubic(0f), 3);
        Assert.Equal(1f, StripAnimationMath.EaseOutCubic(1f), 3);
        Assert.True(StripAnimationMath.EaseOutBack(0.6f) > 1f);

        float alpha = StripAnimationMath.BreathingAlpha(250, 0.4f, 1.0f, 1000f);
        Assert.InRange(alpha, 0.4f, 1.0f);

        var badge2 = CountBadgeSpec.Measure(2, 34f, 48f);
        Assert.Equal("×2", badge2.Text);
        Assert.InRange(badge2.FontSize, 12, 16);
        Assert.True(badge2.Width <= 34f && badge2.Height >= 18f);

        var badge12 = CountBadgeSpec.Measure(12, 30f, 48f);
        Assert.Equal("×12", badge12.Text);
        Assert.True(badge12.Width <= 30f && badge12.FontSize >= 9);
    }

    [Fact]
    public void CardDescriptionTemplateExpandsBracesForRailgunAndHighRiseCannon()
    {
        const string railgun = "指定{range=5}格内的一个怪物，造成{damage=6}点伤害";
        Assert.Equal("指定5格内的一个怪物，造成6点伤害", CardTextFormatter.FormatCardDescription(railgun));

        const string buffed = "指定{range=[color=#94FF46]7[/color]}格内的一个怪物，造成{damage=[color=#94FF46]8[/color]}点伤害";
        Assert.Equal("指定[color=#94FF46]7[/color]格内的一个怪物，造成[color=#94FF46]8[/color]点伤害",
            CardTextFormatter.FormatCardDescription(buffed));

        const string highRise = "指定{range=10}格内的一个怪物，造成{damage=3}点伤害，移除目标<img src='ui://xuaw6o8jkva0ay' width='140' height='140'/> <img src='ui://xuaw6o8jkva0az' width='140' height='140'/>且本轮目标无法反击";
        Assert.Equal(
            "指定10格内的一个怪物，造成3点伤害，移除目标<img src='ui://xuaw6o8jkva0ay' width='20' height='20'/> <img src='ui://xuaw6o8jkva0az' width='20' height='20'/>且本轮目标无法反击",
            CardTextFormatter.FormatCardDescription(highRise));

        const string warmFeather = "不能被使用。回合开始时，获得1层【温焰】\n移除{stack=4}层【温焰】：此卡转变为【彩羽】";
        Assert.Equal("不能被使用。回合开始时，获得1层【温焰】\n移除4层【温焰】：此卡转变为【彩羽】",
            CardTextFormatter.FormatCardDescription(warmFeather));
    }

    [Fact]
    public void CardTextFormatterHandlesEdgeCasesAndMatcherFallback()
    {
        Assert.Equal(string.Empty, CardTextFormatter.FormatCardDescription(null));
        Assert.Equal(string.Empty, CardTextFormatter.FormatCardDescription(string.Empty));
        Assert.Equal("普通描述", CardTextFormatter.ExpandTemplate("普通描述"));
        Assert.Equal("{literal=1}", CardTextFormatter.ExpandTemplate("\\{literal=1}"));
        Assert.Equal("空{}", CardTextFormatter.ExpandTemplate("空{}"));
        Assert.Equal("无等号", CardTextFormatter.ExpandTemplate("无等号{empty}"));
        Assert.Equal("未闭合{damage=3", CardTextFormatter.ExpandTemplate("未闭合{damage=3"));
        Assert.Equal("小图<img src='ui://x' width='16' height='16'/>",
            CardTextFormatter.ClampInlineImages("小图<img src='ui://x' width='16' height='16'/>", 20));
        Assert.Equal("非方图<img src=\"ui://x\" width=\"20\" height=\"10\"/>",
            CardTextFormatter.ClampInlineImages("非方图<img src=\"ui://x\" width=\"100\" height=\"50\"/>", 20));

        string recovered = CardTextFormatter.FormatCardDescription("伤害{damage=2}", _ => throw new System.InvalidOperationException());
        Assert.Equal("伤害2", recovered);

        string matched = CardTextFormatter.FormatCardDescription("[Astral=Buff:1]x[/Astral]{damage=3}", s => s.Replace("[Astral=Buff:1]x[/Astral]", "[color=#FFB425]标记[/color]"));
        Assert.Equal("[color=#FFB425]标记[/color]3", matched);
    }

    [Fact]
    public void BattleCostBadgeOnlyAppliesToAttackAndDefendAndStaysCompact()
    {
        Assert.False(CostBadgeSpec.TryMeasure(BattleCardCostStyle.None, 2, 40f, 40f, out _));

        Assert.True(CostBadgeSpec.TryMeasure(BattleCardCostStyle.Attack, 3, 44f, 44f, out var atk));
        Assert.Equal(BattleCardCostStyle.Attack, atk.Style);
        Assert.Equal("3", atk.Text);
        Assert.InRange(atk.FontSize, 10, 15);
        Assert.True(atk.Width <= 44f * 0.55f);

        Assert.True(CostBadgeSpec.TryMeasure(BattleCardCostStyle.Defend, 0, 34f, 34f, out var def0));
        Assert.Equal(BattleCardCostStyle.Defend, def0.Style);
        Assert.Equal("0", def0.Text);
        Assert.True(def0.Width <= 34f * 0.55f && def0.Height >= 14f);

        Assert.True(CostBadgeSpec.TryMeasure(BattleCardCostStyle.Attack, -2, 40f, 40f, out var neg));
        Assert.Equal("0", neg.Text);

        Assert.True(CostBadgeSpec.TryMeasure(BattleCardCostStyle.Defend, 12, 34f, 34f, out var def12));
        Assert.Equal("12", def12.Text);
        Assert.True(def12.Width <= 34f * 0.55f && def12.FontSize >= 9);
    }

    [Fact]
    public void CardTooltipMetaOmitsCostForNonBattleCardsAndKeepsBattleCost()
    {
        // 效果/反击/诅咒/建筑牌无战斗费用，悬停副标题不应出现“费用 0”
        Assert.Equal("效果", CardTextFormatter.FormatCardMeta("效果", BattleCardCostStyle.None, 0, 0, false));
        Assert.Equal("效果 · 净化 1 · 临时牌", CardTextFormatter.FormatCardMeta("效果", BattleCardCostStyle.None, 0, 1, true));
        Assert.Equal("反击", CardTextFormatter.FormatCardMeta("反击", BattleCardCostStyle.None, 0, 0, false));
        Assert.Equal("诅咒 · 临时牌", CardTextFormatter.FormatCardMeta("诅咒", BattleCardCostStyle.None, 0, 0, true));
        Assert.Equal("建筑", CardTextFormatter.FormatCardMeta("建筑", BattleCardCostStyle.None, 0, 0, false));
        Assert.Equal(string.Empty, CardTextFormatter.FormatCardMeta(string.Empty, BattleCardCostStyle.None, 0, 0, false));

        // 攻击/防御战斗牌保留费用（含减费至 0 费的情况）
        Assert.Equal("攻击 · 费用 3", CardTextFormatter.FormatCardMeta("攻击", BattleCardCostStyle.Attack, 3, 0, false));
        Assert.Equal("防御 · 费用 0 · 净化 2", CardTextFormatter.FormatCardMeta("防御", BattleCardCostStyle.Defend, 0, 2, false));
        Assert.Equal("攻击", CardTextFormatter.FormatCardMeta("攻击", BattleCardCostStyle.Attack, -1, 0, false));
    }

    [Fact]
    public void AltArtCardPrefersItemIconOverSpineBackgroundAndFallsBackSafely()
    {
        // 对怪板砖（21013 / 13021013）等异画卡的 AccountBackground 只是纯背景，主体在 Spine 中，
        // 必须优先使用 ItemInfoConfigure.ShowIcon（UT_Item_AltArt_*）完整缩略图。
        Assert.Equal("UT_Item_AltArt_13020013", CardArtResolver.ResolveUrl(
            isAltArtCard: true,
            isVideo: false,
            viewKey: "UT_IAltArt_13020013",
            cardFrontSpineKey: "SpineHandCard_13020013",
            altArtItemIcon: "UT_Item_AltArt_13020013",
            defaultImage: "UT_HandCard_20013"));

        // 全图/视频异画有道具图标时同样优先使用方形合成图标。
        Assert.Equal("UT_Item_AltArt_13021002", CardArtResolver.ResolveUrl(
            isAltArtCard: true,
            isVideo: true,
            viewKey: "VHandCard_13021002",
            cardFrontSpineKey: "",
            altArtItemIcon: "UT_Item_AltArt_13021002",
            defaultImage: "UT_HandCard_21002"));

        // Spine 异画若缺失道具图标，回退原版卡图，不展示空白纯背景。
        Assert.Equal("UT_HandCard_20013", CardArtResolver.ResolveUrl(
            isAltArtCard: true,
            isVideo: false,
            viewKey: "UT_IAltArt_13020013",
            cardFrontSpineKey: "SpineHandCard_13020013",
            altArtItemIcon: "",
            defaultImage: "UT_HandCard_20013"));

        // 纯静态异画（无 Spine、无 Video）缺失道具图标时可使用 viewKey。
        Assert.Equal("UT_IAltArt_Custom", CardArtResolver.ResolveUrl(
            isAltArtCard: true,
            isVideo: false,
            viewKey: "UT_IAltArt_Custom",
            cardFrontSpineKey: "",
            altArtItemIcon: null,
            defaultImage: "UT_HandCard_20013"));

        // 普通卡继续优先用 viewKey，视频或空时回退 defaultImage。
        Assert.Equal("UT_HandCard_20013", CardArtResolver.ResolveUrl(
            isAltArtCard: false,
            isVideo: false,
            viewKey: "UT_HandCard_20013",
            cardFrontSpineKey: "",
            altArtItemIcon: null,
            defaultImage: "UT_HandCard_20013"));
        Assert.Equal("UT_HandCard_20013", CardArtResolver.ResolveUrl(
            isAltArtCard: false,
            isVideo: true,
            viewKey: "VHandCard_20013",
            cardFrontSpineKey: "",
            altArtItemIcon: null,
            defaultImage: "UT_HandCard_20013"));
    }
}
