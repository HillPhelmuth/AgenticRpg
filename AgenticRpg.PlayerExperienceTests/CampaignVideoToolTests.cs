using AgenticRpg.Core.Agents.Tools;
using AgenticRpg.Core.Agents.Tools.Results;
using AgenticRpg.Core.Models;
using AgenticRpg.Core.Models.Enums;
using AgenticRpg.Core.Repositories;
using AgenticRpg.Core.Rules;
using AgenticRpg.Core.Services;
using AgenticRpg.Core.State;
using AgenticRpg.DiceRoller.Models;
using Microsoft.Extensions.AI;
using Moq;
using System.Text.Json;

namespace AgenticRpg.PlayerExperienceTests;

public class CampaignVideoToolTests
{
    private const string CampaignId = "video-campaign";
    private const string VideoUrl = "https://assets.example/video.mp4";

    [Fact]
    public async Task GameMasterToolQueuesAMilestoneOutsideCombatAndPublishesToCurrentState()
    {
        var original = CreateState();
        var current = CreateState();
        var state = new Mock<IGameStateManager>();
        state.SetupSequence(x => x.GetCampaignStateAsync(CampaignId, default)).ReturnsAsync(original).ReturnsAsync(current);
        var published = new TaskCompletionSource<Narrative>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Setup(x => x.UpdateCampaignStateAsync(current, default))
            .Callback(() => published.TrySetResult(Assert.Single(current.RecentNarratives)))
            .ReturnsAsync(true);
        var narratives = CreateNarrativeRepository();
        var provider = new Mock<ICampaignVideoGenerator>(MockBehavior.Strict);
        var clip = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Setup(x => x.GenerateEventAsync(original, It.Is<string>(s => s.Contains("cinematic") && s.Contains("opened the gate"))))
            .Returns(clip.Task);
        var tools = new GameMasterTools(state.Object, narratives.Object, provider.Object);
        var tool = Assert.Single(tools.GetAvailableTools().OfType<AIFunction>(), x => x.Name == nameof(GameMasterTools.GenerateCampaignEventVideo));

        var result = await tool.InvokeAsync(new AIFunctionArguments
        {
            ["campaignId"] = CampaignId,
            ["style"] = "cinematic",
            ["eventDescription"] = "The party opened the gate."
        }, TestContext.Current.CancellationToken);

        Assert.Contains("queued", Assert.IsType<JsonElement>(result).GetString());
        narratives.Verify(x => x.CreateAsync(It.IsAny<Narrative>(), default), Times.Never);
        clip.SetResult(VideoUrl);
        var entry = await published.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(NarrativeVisibility.Global, entry.Visibility);
        Assert.Equal("GameMaster", entry.AgentType);
        Assert.Equal("CampaignVideo", entry.Type);
        Assert.Contains(VideoUrl, entry.Content);
        Assert.Empty(original.RecentNarratives);
    }

    [Fact]
    public async Task CombatCompletionSavesBeforeQueuedRecapAndKeepsGmInControl()
    {
        var encounter = new CombatEncounter { CampaignId = CampaignId };
        var game = CreateState();
        game.CurrentCombat = encounter;
        var state = new Mock<IGameStateManager>();
        state.Setup(x => x.GetCampaignStateAsync(CampaignId, default)).ReturnsAsync(game);
        var saved = false;
        var published = new TaskCompletionSource<Narrative>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Setup(x => x.UpdateCampaignStateAsync(game, default))
            .Callback(() =>
            {
                saved = true;
                var entry = game.RecentNarratives.Find(x => x.Type == "CombatVideo");
                if (entry is not null)
                {
                    published.TrySetResult(entry);
                }
            })
            .ReturnsAsync(true);
        var provider = new Mock<ICampaignVideoGenerator>(MockBehavior.Strict);
        var clip = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Setup(x => x.GenerateCombatRecapAsync(encounter, CampaignId))
            .Callback(() => Assert.True(saved))
            .Returns(clip.Task);
        var tools = new CombatTools(state.Object, new CombatRulesEngine(),
            CreateNarrativeRepository().Object, Mock.Of<IRollDiceService>(), provider.Object);

        var response = await tools.EndCombat("The enemy retreated.", CombatVictor.Draw, new CombatRewards(), CampaignId);

        Assert.True(JsonSerializer.Deserialize<EndCombatResult>(response)!.Success);
        Assert.True(saved);
        Assert.Null(game.CurrentCombat);
        Assert.Equal("GameMaster", game.ActiveAgent);
        Assert.Single(game.RecentNarratives);
        clip.SetResult(VideoUrl);
        var entry = await published.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("Combat", entry.AgentType);
        Assert.Contains(VideoUrl, entry.Content);
    }

    [Fact]
    public async Task ProviderFailureDoesNotPublishAClip()
    {
        var state = new Mock<IGameStateManager>(MockBehavior.Strict);
        var narratives = new Mock<INarrativeRepository>(MockBehavior.Strict);
        await CampaignVideoNarrative.QueueAsync(
            () => Task.FromException<string>(new InvalidOperationException("Provider failed")),
            CampaignId, "CampaignVideo", "GameMaster", state.Object, narratives.Object);
        Assert.Empty(narratives.Invocations);
        Assert.Empty(state.Invocations);
    }

    private static GameState CreateState()
    {
        var state = new GameState();
        state.Campaign.Id = CampaignId;
        return state;
    }

    private static Mock<INarrativeRepository> CreateNarrativeRepository()
    {
        var mock = new Mock<INarrativeRepository>();
        mock.Setup(x => x.CreateAsync(It.IsAny<Narrative>(), default)).ReturnsAsync((Narrative entry, CancellationToken _) => entry);
        return mock;
    }
}

