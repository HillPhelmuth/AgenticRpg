using System.Text.Json;
using AgenticRpg.Core.Agents.Tools;
using AgenticRpg.Core.Agents.Tools.Results;
using AgenticRpg.Core.Models;
using AgenticRpg.Core.Models.Enums;
using AgenticRpg.Core.Models.Game;
using AgenticRpg.Core.Repositories;
using AgenticRpg.Core.Rules;
using AgenticRpg.Core.Services;
using AgenticRpg.Core.State;
using AgenticRpg.DiceRoller.Models;
using Moq;

namespace AgenticRpg.PlayerExperienceTests;

public class CombatRewardTests
{
    [Fact]
    public async Task VictorySavesAllCoinsAndTypedLootToSurvivingCharacters()
    {
        var game = CreateGame();
        var first = game.Characters[0];
        var second = game.Characters[1];
        var fallen = game.Characters[2];
        first.Inventory.Add(new InventoryItem { Id = "dagger", Name = "Old dagger" });
        var rewards = new CombatRewards
        {
            Gold = 5,
            ExperiencePoints = 25,
            SimpleLoot = [new InventoryItem { Name = "Rope", Quantity = 2 }],
            WeaponsLoot = [new WeaponItem { Id = "dagger", Name = "Dagger", DamageDice = "1d4" }],
            ArmorLoot = [new ArmorItem { Name = "Leather", ArmorClassBonus = 2 }],
            MagicLoot = [new MagicItem { Name = "Wand", ChargesRemaining = 3 }]
        };
        var tools = CreateTools(game, out var state);
        GameState? saved = null;
        state.Setup(x => x.UpdateCampaignStateAsync(game, default)).Callback(() =>
            saved = JsonSerializer.Deserialize<GameState>(JsonSerializer.Serialize(game))).ReturnsAsync(true);

        var result = ReadResult(await tools.EndCombat("Enemy defeated", CombatVictor.Party, rewards, game.CampaignId));
        var repeat = ReadResult(await tools.EndCombat("Enemy defeated", CombatVictor.Party, rewards, game.CampaignId));

        Assert.True(result.Success);
        Assert.Equal(5, result.Rewards!.Gold);
        Assert.False(repeat.Success);
        state.Verify(x => x.UpdateCampaignStateAsync(game, default), Times.Once);
        Assert.NotNull(saved);
        Assert.Null(saved.CurrentCombat);
        Assert.Equal(5, Assert.Single(saved.PartyCombatRewards).Gold);
        Assert.Contains("Gold: 5", Assert.Single(saved.RecentNarratives).Content);
        Assert.Contains("Rewards Already Awarded", Assert.IsType<JsonElement>(saved.Metadata["HandoffContext"]).GetString());
        var savedFirst = Assert.Single(saved.Characters, character => character.Id == first.Id);
        var savedSecond = Assert.Single(saved.Characters, character => character.Id == second.Id);
        var savedFallen = Assert.Single(saved.Characters, character => character.Id == fallen.Id);
        Assert.Equal(3, savedFirst.Gold);
        Assert.Equal(2, savedSecond.Gold);
        Assert.Equal(25, savedFirst.Experience);
        Assert.Equal(25, savedSecond.Experience);
        Assert.Equal(7, savedFirst.CurrentHP);
        Assert.Equal(4, savedSecond.CurrentHP);
        Assert.Equal(2, savedFirst.Inventory.Single(item => item.Name == "Rope").Quantity);
        Assert.Equal(2, Assert.Single(savedFirst.Inventory.OfType<ArmorItem>()).ArmorClassBonus);
        var dagger = Assert.Single(savedSecond.Inventory.OfType<WeaponItem>());
        Assert.Equal("1d4", dagger.DamageDice);
        Assert.NotEqual("dagger", dagger.Id);
        Assert.Equal(3, Assert.Single(savedSecond.Inventory.OfType<MagicItem>()).ChargesRemaining);
        Assert.Equal(0, savedFallen.Gold);
        Assert.Equal(0, savedFallen.Experience);
        Assert.Empty(savedFallen.Inventory);
    }

    [Fact]
    public async Task VictoryWithOnlyXpProvidesCoinsAndSalvage()
    {
        var game = CreateGame();
        var tools = CreateTools(game, out _);

        var result = ReadResult(await tools.EndCombat("Enemy defeated", CombatVictor.Party,
            new CombatRewards { ExperiencePoints = 25 }, game.CampaignId));

        Assert.True(result.Success);
        Assert.Equal(2, result.Rewards!.Gold);
        Assert.Equal(1, game.Characters[0].Gold);
        Assert.Equal(1, game.Characters[1].Gold);
        Assert.Equal("Goblin salvage", Assert.Single(game.Characters.SelectMany(character => character.Inventory)).Name);
    }

    [Fact]
    public async Task RetreatWithAnEnemyStillStandingDoesNotAwardLoot()
    {
        var game = CreateGame();
        game.CurrentCombat!.EnemyMonsters[0].CurrentHP = 1;
        var tools = CreateTools(game, out var state);
        var rewards = new CombatRewards { Gold = 5, SimpleLoot = [new InventoryItem { Name = "Rope" }] };

        var prematureVictory = ReadResult(await tools.EndCombat("Enemy defeated", CombatVictor.Party, rewards, game.CampaignId));
        var retreat = ReadResult(await tools.EndCombat("The party retreated", CombatVictor.Draw, rewards, game.CampaignId));

        Assert.False(prematureVictory.Success);
        Assert.True(retreat.Success);
        Assert.Equal(0, retreat.Rewards!.Gold);
        Assert.All(game.Characters, character =>
        {
            Assert.Equal(0, character.Gold);
            Assert.Empty(character.Inventory);
        });
        state.Verify(x => x.UpdateCampaignStateAsync(game, default), Times.Once);
    }

    private static GameState CreateGame()
    {
        // All three share a display name to exercise reward allocation by character ID.
        var first = new Character { Name = "Hero", CurrentHP = 8 };
        var second = new Character { Name = "Hero", CurrentHP = 5 };
        var fallen = new Character { Name = "Hero", CurrentHP = 0 };
        return new GameState
        {
            Characters = [first, second, fallen],
            CurrentCombat = new CombatEncounter
            {
                PartyCharacters =
                [
                    new Character { Id = first.Id, Name = first.Name, CurrentHP = 7 },
                    new Character { Id = second.Id, Name = second.Name, CurrentHP = 4 },
                    new Character { Id = fallen.Id, Name = fallen.Name, CurrentHP = 0 }
                ],
                EnemyMonsters =
                [
                    new RpgMonster { Name = "Goblin", Description = "Goblin", DefaultAttack = new WeaponItem() }
                ]
            }
        };
    }

    private static CombatTools CreateTools(GameState game, out Mock<IGameStateManager> state)
    {
        state = new Mock<IGameStateManager>();
        state.Setup(x => x.GetCampaignStateAsync(game.CampaignId, default)).ReturnsAsync(game);
        state.Setup(x => x.UpdateCampaignStateAsync(game, default)).ReturnsAsync(true);
        var narratives = new Mock<INarrativeRepository>();
        narratives.Setup(x => x.CreateAsync(It.IsAny<Narrative>(), default))
            .ReturnsAsync((Narrative entry, CancellationToken _) => entry);
        var video = new Mock<ICampaignVideoGenerator>();
        video.Setup(x => x.GenerateCombatRecapAsync(It.IsAny<CombatEncounter>(), game.CampaignId)).ReturnsAsync("");
        return new CombatTools(state.Object, new CombatRulesEngine(), narratives.Object, Mock.Of<IRollDiceService>(), video.Object);
    }

    private static EndCombatResult ReadResult(string response) => JsonSerializer.Deserialize<EndCombatResult>(response)!;
}
