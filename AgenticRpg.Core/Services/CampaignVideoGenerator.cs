using AgenticRpg.Core.Models;
using AgenticRpg.Core.Models.Enums;
using AgenticRpg.Core.Repositories;
using AgenticRpg.Core.State;
using System.Net;

namespace AgenticRpg.Core.Services;

public interface ICampaignVideoGenerator
{
    Task<string> GenerateEventAsync(GameState campaign, string instructions);
    Task<string> GenerateCombatRecapAsync(CombatEncounter encounter, string campaignId);
}

internal sealed class OpenRouterCampaignVideoGenerator : ICampaignVideoGenerator
{
    public static OpenRouterCampaignVideoGenerator Instance { get; } = new();

    public async Task<string> GenerateEventAsync(GameState campaign, string instructions)
    {
        var prompt = await VideoGenService.GeneratePromptFromGameState(campaign, instructions);
        return await GenerateAsync(prompt.VideoInstructions, campaign.CampaignId, "CampaignVideo");
    }

    public async Task<string> GenerateCombatRecapAsync(CombatEncounter encounter, string campaignId)
    {
        var prompt = await VideoGenService.GenerateVideoPromptAsync(encounter);
        return await GenerateAsync(
            "Combat video. Side view profile perspective throughout. " + prompt.VideoInstructions,
            campaignId, "CombatVideo");
    }

    private static Task<string> GenerateAsync(string prompt, string campaignId, string filePrefix) =>
        OpenRouterVideoGenService.GenerateVideoAsync(
            new OpenRouterVideoGenerationRequest
            {
                Prompt = prompt,
                Duration = 8,
                Resolution = "768p",
                AspectRatio = "16:9"
            },
            campaignId,
            filePrefix,
            timeout: TimeSpan.FromMinutes(10));
}

internal static class CampaignVideoNarrative
{
    public static Task QueueAsync(
        Func<Task<string>> generate,
        string campaignId,
        string type,
        string agentType,
        IGameStateManager stateManager,
        INarrativeRepository narrativeRepository)
    {
        return Task.Run(async () =>
        {
            try
            {
                var url = await generate();
                if (string.IsNullOrWhiteSpace(url))
                {
                    return;
                }

                // The campaign can advance while the video is being rendered.
                var state = await stateManager.GetCampaignStateAsync(campaignId);
                if (state is null)
                {
                    return;
                }

                var narrative = await narrativeRepository.CreateAsync(new Narrative
                {
                    CampaignId = campaignId,
                    Content = $"""
                        <video controls>
                            <source src="{WebUtility.HtmlEncode(url)}" type="video/mp4">
                            Your browser does not support the video tag.
                        </video>
                        """,
                    Type = type,
                    Visibility = NarrativeVisibility.Global,
                    AgentType = agentType,
                    Timestamp = DateTime.UtcNow
                });
                state.RecentNarratives.Add(narrative);
                await stateManager.UpdateCampaignStateAsync(state);
            }
            catch (Exception ex)
            {
                // Optional video generation must never block or roll back the game.
                Console.Error.WriteLine($"{type} generation failed for campaign {campaignId}: {ex}");
            }
        });
    }
}

