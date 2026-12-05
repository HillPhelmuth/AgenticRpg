using AgenticRpg.Core.Agents.Tools.Results;
using AgenticRpg.Core.Models;
using AgenticRpg.Core.Models.Enums;
using AgenticRpg.Core.Models.Game;
using AgenticRpg.Core.Repositories;
using AgenticRpg.Core.Rules;
using AgenticRpg.Core.State;
using AgenticRpg.DiceRoller.Models;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using AgenticRpg.Core.Services;
using Microsoft.Extensions.AI;
using Location = AgenticRpg.DiceRoller.Models.Location;
// ReSharper disable All

namespace AgenticRpg.Core.Agents.Tools;

/// <summary>
/// Combat-related tools for the Combat Agent to manage tactical combat encounters
/// </summary>
public class CombatTools(
    IGameStateManager stateManager,
    CombatRulesEngine rulesEngine,
    INarrativeRepository narrativeRepository,
    IRollDiceService rollDiceService, ICampaignVideoGenerator? videoGenerator = null) : IAITools
{
    private readonly Random _random = new();

    public List<AITool> GetAvailableTools()
    {
        return
        [
            AIFunctionFactory.Create(ExecutePlayerWeaponAttack),
            AIFunctionFactory.Create(ExecuteMonsterWeaponAttack),
            AIFunctionFactory.Create(ExecutePlayerSpellAttack),
            AIFunctionFactory.Create(ProcessSavingThrow),
            AIFunctionFactory.Create(DetermineInitiative),
            AIFunctionFactory.Create(ResolveSpecialAbility),
            AIFunctionFactory.Create(EndCombat)
        ];
    }

    #region Helpers

    private async Task<int> RollTopD20Async(string campaignId, RollDiceWindowOptions windowOptions, bool isManual, string? playerId, int rollWindows)
    {
        var parameters = CreateRollParameters(DieType.D20, 1, isManual, playerId);
        var result = await rollDiceService.RequestDiceRoll(campaignId, parameters, windowOptions, rollWindows);
        return result.OrderByDescending(x => x?.Results?.Total).FirstOrDefault()?.Results?.Total ?? 0;
    }

    // Rolls damage dice and returns the summed total.
    private async Task<int> RollDiceSumAsync(string campaignId, RollDiceWindowOptions windowOptions, DieType dieType, int numberOfRolls, bool isManual, string? playerId)
    {
        var parameters = CreateRollParameters(dieType, numberOfRolls, isManual, playerId);
        var rolls = await rollDiceService.RequestDiceRoll(campaignId, parameters, windowOptions);
        return rolls.Sum(r => r.Results.Total);
    }

    // Serializes a CombatAttackResult error response.
    private static string SerializeCombatAttackError(string error)
    {
        return JsonSerializer.Serialize(new CombatAttackResult
        {
            Success = false,
            Message = "",
            Error = error
        });
    }

    private static RollDiceWindowOptions CreateRollWindowOptions(string title, Location location)
    {
        return new RollDiceWindowOptions
        {
            Title = title,
            Location = location,
            Style = "width:max-content;min-width:40vw;height:max-content"
        };
    }

    // Creates roll parameters with optional player targeting.
    private static RollDiceParameters CreateRollParameters(DieType dieType, int numberOfRolls, bool isManual, string? playerId)
    {
        var parameters = new RollDiceParameters
        {
            DieType = dieType,
            NumberOfRolls = numberOfRolls,
            IsManual = isManual
        };

        if (!string.IsNullOrWhiteSpace(playerId))
        {
            parameters.Set("PlayerId", playerId);
        }

        return parameters;
    }


    #endregion
   
    [Description("Executes a melee or ranged weapon attack for a player character against an enemy monster. Parameters: attackerId (character id or name), targetId (monster name), weapon, campaignId. Returns JSON with attack roll, target AC, hit success, and damage roll if hit.")]
    public async Task<string> ExecutePlayerWeaponAttack(
        [Description("The unique ID of the combatant making the attack (attacker).")] string attackerId,
        [Description("The unique ID of the combatant being attacked (target/defender).")] string targetId,
        [Description("The name of the weapon (or weapon-like monster feature) attack being used (e.g., 'Longsword', 'Claws', 'LongBow').")] WeaponItem weapon,
        [Description("The unique ID of the campaign where this combat is occurring.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        
        if (gameState?.CurrentCombat == null)
        {
            return SerializeCombatAttackError("No active combat");
        }

        if (gameState?.CurrentCombat.InitiativeOrder.Count == 0)
        {
            return SerializeCombatAttackError("Initiative order is empty. Invoke `DetermineInitiative` to start combat.");
        }
        var attacker = gameState.CurrentCombat.FindPartyCharacter(attackerId);
        var target = gameState.CurrentCombat.FindEnemyMonster(targetId);

        if (attacker == null || target == null)
        {
            return SerializeCombatAttackError("Attacker or target not found");
        }
        var ownedWeapon = new[] { attacker.Equipment.MainHand, attacker.Equipment.OffHand as WeaponItem }
            .FirstOrDefault(w => w is not null && (w.Id == weapon.Id || w.Name == weapon.Name));
        if (ownedWeapon is null) return SerializeCombatAttackError("Equip that weapon before attacking.");
        weapon = ownedWeapon;

        // Player attacks are always manual rolls.
        var windowOptions = CreateRollWindowOptions(
            $"{attackerId}: Roll 1d20 {WeaponMechanics.Signed(WeaponMechanics.For(attacker, weapon).Attack)} to attack {targetId} with {weapon.Name}",
            Location.Center);

        var roll = await RollTopD20Async(campaignId, windowOptions, true, attacker.PlayerId, 1);

        var breakdown = WeaponMechanics.For(attacker, weapon);
        var attackModifier = breakdown.Attack;
        // Roll attack
        var attackResult = rulesEngine.ResolveAttack(attackModifier, target.ArmorClass, roll);
        var isHit = attackResult.IsHit;
        var isCritical = attackResult.IsCritical;

        var damage = 0;
        if (isHit)
        {
            var dieType = weapon.GetDieType();
            var numberOfDice = weapon.GetDieRollCount();

            var damageWindowOptions = CreateRollWindowOptions(
                $"Roll {numberOfDice}{dieType} for {weapon.Name} damage",
                Location.Center);

            var rawRollValue = await RollDiceSumAsync(campaignId, damageWindowOptions, dieType, numberOfDice, true, attacker.PlayerId);
            damage = breakdown.Damage(rawRollValue, isCritical);
            target.CurrentHP = Math.Max(0, target.CurrentHP - damage);
        }

        var targetDefeated = target.CurrentHP <= 0;
        gameState.CurrentCombat.NextTurn();
        // Add to combat log
        gameState.CurrentCombat.CombatLog.Add(new CombatLogEntry
        {
            Round = gameState.CurrentCombat.Round,
            CombatantId = attackerId,
            CombatantName = attacker.Name,
            ActionType = "Attack",
            Description = $"{attacker.Name} attacks {target.Name} with {weapon.Name} " + (isHit ? $"and hits for {damage} damage!" : "but misses. (sad face)"),
            TargetId = targetId,
            TargetName = target.Name,
            RollResult = attackResult.Total,
            IsCritical = isCritical,
            DamageDealt = damage
        });

        await stateManager.UpdateCampaignStateAsync(gameState);

        return JsonSerializer.Serialize(new CombatAttackResult
        {
            Success = true,
            AttackerName = attacker.Name,
            TargetName = target.Name,
            SourceName = weapon.Name,
            SourceType = "Weapon",
            AttackRoll = attackResult.Roll,
            AttackModifier = attackModifier,
            TotalAttack = attackResult.Total,
            TargetAC = target.ArmorClass,
            IsHit = isHit,
            IsCritical = isCritical,
            Damage = damage,
            TargetHP = target.CurrentHP,
            TargetMaxHP = target.MaxHP,
            TargetDefeated = targetDefeated,
            AttackExplanation = breakdown.AttackExplanation,
            DamageExplanation = breakdown.DamageExplanation,
            Message = isHit
                ? (isCritical
                    ? $"Critical hit! Attack {attackResult.Total} vs AC {target.ArmorClass}. Damage {damage}."
                    : $"Hit! Attack {attackResult.Total} vs AC {target.ArmorClass}. Damage {damage}.")
                : $"Miss. Attack {attackResult.Total} vs AC {target.ArmorClass}."
        });
    }

    [Description("Executes a melee or ranged weapon attack for an enemy monster against a player character. Parameters: attackerId (monster name), targetId (character id or name), weapon, campaignId. Returns JSON with attack roll, target AC, hit success, and damage roll if hit.")]
    public async Task<string> ExecuteMonsterWeaponAttack(
        [Description("The monster name (attacker). Must match an enemy monster in the current combat.")] string attackerId,
        [Description("The character id or name (target/defender). Must match a party character in the current combat.")] string targetId,
        [Description("The monster's chosen attack represented as a WeaponItem (e.g., Claws/Bite mapped to a weapon-like attack).")] WeaponItem weapon,
        [Description("The unique ID of the campaign where this combat is occurring.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        if (gameState?.CurrentCombat == null)
        {
            return SerializeCombatAttackError("No active combat");
        }
        if (gameState?.CurrentCombat.InitiativeOrder.Count == 0)
        {
            return SerializeCombatAttackError("Initiative order is empty. Invoke `DetermineInitiative` to start combat.");
        }
        var attacker = gameState.CurrentCombat.FindEnemyMonster(attackerId);
        var target = gameState.CurrentCombat.FindPartyCharacter(targetId);

        if (attacker == null || target == null)
        {
            return SerializeCombatAttackError("Attacker or target not found");
        }
        if (attacker.CurrentHP <= 0)
        {
            return SerializeCombatAttackError("Attacker is defeated");
        }

        var windowOptions = CreateRollWindowOptions(
            $"{attacker.Name}:Roll {1}{DieType.D20} to attack {target.Name} with {weapon.Name}",
            Location.TopRight);

        var roll = await RollTopD20Async(campaignId, windowOptions, false, null, 1);

        var breakdown = WeaponMechanics.ForMonster(attacker.Might, attacker.Agility, weapon);
        var attackModifier = breakdown.Attack;

        var attackResult = rulesEngine.ResolveAttack(attackModifier, target.ArmorClass, roll);
        var isHit = attackResult.IsHit;
        var isCritical = attackResult.IsCritical;

        var damage = 0;
        if (isHit)
        {
            var dieType = weapon.GetDieType();
            var numberOfDice = weapon.GetDieRollCount();

            var damageWindowOptions = CreateRollWindowOptions(
                $"Roll {numberOfDice}{dieType} for {weapon.Name} damage",
                Location.Center);

            var rawRollValue = await RollDiceSumAsync(campaignId, damageWindowOptions, dieType, numberOfDice, false, null);
            damage = breakdown.Damage(rawRollValue, isCritical);

            // Apply to TempHP first.
            if (target.CurrentHP > 0)
            {
                var tempLoss = Math.Min(target.CurrentHP, damage);
                target.CurrentHP -= tempLoss;
                damage -= tempLoss;
            }

            if (damage > 0)
            {
                target.CurrentHP = Math.Max(0, target.CurrentHP - damage);
            }
        }

        var targetDefeated = target.CurrentHP <= 0;
        gameState.CurrentCombat.NextTurn();
        gameState.CurrentCombat.CombatLog.Add(new CombatLogEntry
        {
            Round = gameState.CurrentCombat.Round,
            CombatantId = attacker.Name ?? attackerId,
            CombatantName = attacker.Name ?? attackerId,
            ActionType = "Attack",
            Description = $"{attacker.Name} attacks {target.Name} with {weapon.Name} " + (isHit ? $"and hits for {damage} damage! Ouch!" : "but misses. (Ha!)"),
            TargetId = target.Id,
            TargetName = target.Name,
            RollResult = attackResult.Total,
            IsCritical = isCritical,
            DamageDealt = damage
        });

        await stateManager.UpdateCampaignStateAsync(gameState);

        return JsonSerializer.Serialize(new CombatAttackResult
        {
            Success = true,
            AttackerName = attacker.Name ?? attackerId,
            TargetName = target.Name,
            SourceName = weapon.Name,
            SourceType = "Weapon",
            AttackRoll = attackResult.Roll,
            AttackModifier = attackModifier,
            TotalAttack = attackResult.Total,
            TargetAC = target.ArmorClass,
            IsHit = isHit,
            IsCritical = isCritical,
            Damage = damage,
            TargetHP = target.CurrentHP,
            TargetMaxHP = target.MaxHP,
            TargetDefeated = targetDefeated,
            AttackExplanation = breakdown.AttackExplanation,
            DamageExplanation = breakdown.DamageExplanation,
            Message = isHit
                ? (isCritical
                    ? $"Critical hit! Attack {attackResult.Total} vs AC {target.ArmorClass}. Damage {damage}."
                    : $"Hit! Attack {attackResult.Total} vs AC {target.ArmorClass}. Damage {damage}.")
                : $"Miss. Attack {attackResult.Total} vs AC {target.ArmorClass}."
        });
    }

    public async Task<string> ExecutePlayerSpellAttack(
        [Description("The unique ID of the combatant casting the spell (attacker).")] string attackerId,
        [Description("The unique ID of the combatant being attacked (target/defender).")] string targetId,
        [Description("The name of the spell being used (e.g., 'Fireball', 'Magic Missile').")] Spell spell,

        [Description("The unique ID of the campaign where this combat is occurring.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        if (gameState?.CurrentCombat == null)
        {
            return JsonSerializer.Serialize(new CombatAttackResult
            {
                Success = false,
                Message = "",
                Error = "No active combat"
            });
        }
        if (gameState?.CurrentCombat.InitiativeOrder.Count == 0)
        {
            return JsonSerializer.Serialize(new CombatAttackResult
            {
                Success = false,
                Message = "",
                Error = "Initiative order is empty. Invoke `DetermineInitiative` to start combat."
            });
        }
        var attacker = gameState.CurrentCombat.FindPartyCharacter(attackerId);
        var target = gameState.CurrentCombat.FindEnemyMonster(targetId);
        
        if (attacker == null || target == null)
        {
            return JsonSerializer.Serialize(new CombatAttackResult
            {
                Success = false,
                Message = "",
                Error = "Attacker or target not found"
            });
        }
        var attackerSpell = attacker.KnownSpells.FirstOrDefault(s => s.Id == spell.Id || s.Name == spell.Name);
        if (attackerSpell is null) return SerializeCombatAttackError("That character does not know this spell.");
        spell = attackerSpell;
        var spellCost = PlayerActionRules.SpellCost(attackerSpell);
        if (attacker.CurrentMP < spellCost)
        {
            return JsonSerializer.Serialize(new CombatAttackResult
            {
                Success = false,
                Message = "",
                Error = "Not enough MP"
            });
        }
        attacker.CurrentMP -= spellCost;
        // Spells always hit. The target may make a saving throw to reduce effects.
        // # Reason: The system is being simplified away from attack-vs-AC spell mechanics.

        var spellEffect = attackerSpell.Effect;

        // Default spellcasting modifier to Wits for player casters.
        var spellcastingModifier = AttributeCalculator.CalculateModifier(attacker.Attributes[AttributeType.Wits]);

        // Default save DC: 8 + spellcasting modifier.
        // # Reason: We don't currently store spell save DCs per spell/effect.
        var saveDc = 8 + spellcastingModifier;

        // Pick a save attribute.
        // If the effect declares a damage type we can infer a reasonable default, otherwise use Vitality.
        var saveAttribute = spellEffect.SavingThrowDamageType switch
        {
            DamageType.Fire or DamageType.Cold or DamageType.Lightning or DamageType.Poison => AttributeType.Vitality,
            DamageType.Necrotic or DamageType.Radiant or DamageType.Magical => AttributeType.Wits,
            DamageType.Psychic => AttributeType.Presence,
            DamageType.Force or DamageType.Thunder => AttributeType.Might,
            DamageType.Acid => AttributeType.Agility,
            _ => AttributeType.Vitality
        };

        // Roll target saving throw (auto, non-player).
        var saveWindowOptions = new RollDiceWindowOptions
        {
            Title = $"{target.Name}:Roll 1{DieType.D20} to resist {attackerSpell.Name} (DC {saveDc} {saveAttribute})",
            Location = Location.TopRight,
            Style = "width:max-content;min-width:40vw;height:max-content"
        };

        var saveRoll = await RollTopD20Async(campaignId, saveWindowOptions, false, attacker.PlayerId, 1);

        var inferredSaveModifier = saveAttribute switch
        {
            AttributeType.Might => AttributeCalculator.CalculateModifier(target.Might),
            AttributeType.Agility => AttributeCalculator.CalculateModifier(target.Agility),
            AttributeType.Vitality => AttributeCalculator.CalculateModifier(target.Vitality),
            AttributeType.Wits => AttributeCalculator.CalculateModifier(target.Wits),
            AttributeType.Presence => AttributeCalculator.CalculateModifier(target.Presence),
            _ => 0
        };

        var saveTotal = saveRoll + inferredSaveModifier;
        var saveSucceeded = saveTotal >= saveDc;

        var damage = 0;
        var rawEffectMagnitude = spellEffect.EffectMagnitude;
        var appliedEffectMagnitude = rawEffectMagnitude;

        // Resolve damage only when the spell has dice.
        var levelEffectDice = spellEffect.GetLevelEffectDice(attacker.Level);
        if (levelEffectDice is { Length: > 0 })
        {
            var parts = levelEffectDice.Trim().ToLowerInvariant().Split('d', '+');
            if (parts.Length >= 2 &&
                int.TryParse(parts[0], out var diceCount) &&
                Enum.TryParse<DieType>(parts[1], out var diceSides))
            {
                var damageWindowOptions = new RollDiceWindowOptions
                {
                    Title = $"Roll {diceCount}{diceSides} for {attackerSpell.Name} damage",
                    Location = Location.Center,
                    Style = "width:max-content;min-width:40vw;height:max-content"
                };

                // Reason: Player spell damage dice should only show for the casting player.
                var rawRollValue = await RollDiceSumAsync(campaignId, damageWindowOptions, diceSides, diceCount, true, attacker.PlayerId);
                if (parts.Length > 2 && int.TryParse(parts[2], out var bonus))
                {
                    // Add any flat bonus to damage magnitude.
                    rawRollValue += bonus;
                }
                if (saveSucceeded)
                {
                    // Success on the save halves the damage and magnitude.
                    rawRollValue = (int)Math.Floor(rawRollValue / 2.0);
                    appliedEffectMagnitude = (int)Math.Floor(rawEffectMagnitude / 2.0);
                }

                damage = rawRollValue + appliedEffectMagnitude + 50;
                target.CurrentHP = Math.Max(0, target.CurrentHP - damage);
            }
        }
        else
        {
            if (saveSucceeded)
            {
                appliedEffectMagnitude = (int)Math.Floor(rawEffectMagnitude / 2.0);
            }
        }

        var targetDefeated = target.CurrentHP <= 0;
        gameState.CurrentCombat.NextTurn();
        gameState.CurrentCombat.CombatLog.Add(new CombatLogEntry
        {
            Round = gameState.CurrentCombat.Round,
            CombatantId = attackerId,
            CombatantName = attacker.Name,
            ActionType = "Spell",
            Description = saveSucceeded
                ? $"{attacker.Name} casts {attackerSpell.Name} at {target.Name}. {target.Name} resists (Save {saveTotal} vs DC {saveDc}) - total damage: {damage}"
                : $"{attacker.Name} casts {attackerSpell.Name} at {target.Name}. {target.Name} fails to resist (Save {saveTotal} vs DC {saveDc}) - total damage: {damage}",
            TargetId = targetId,
            TargetName = target.Name,
            RollResult = saveTotal,
            IsCritical = false,
            DamageDealt = damage
        });

        await stateManager.UpdateCampaignStateAsync(gameState);

        return JsonSerializer.Serialize(new CombatAttackResult
        {
            Success = true,
            AttackerName = attacker.Name,
            TargetName = target.Name,
            SourceName = attackerSpell.Name,
            SourceType = "Spell",
            AttackRoll = 0,
            AttackModifier = spellcastingModifier,
            TotalAttack = 0,
            TargetAC = target.ArmorClass,
            IsHit = true,
            IsCritical = false,
            Damage = damage,
            TargetHP = target.CurrentHP,
            TargetMaxHP = target.MaxHP,
            TargetDefeated = targetDefeated,
            Message = damage > 0
                ? (saveSucceeded
                    ? $"{attackerSpell.Name} hits automatically. Save succeeds ({saveTotal} vs DC {saveDc}) so damage is reduced to {damage}."
                    : $"{attackerSpell.Name} hits automatically. Save fails ({saveTotal} vs DC {saveDc}) so damage is {damage}.")
                : (saveSucceeded
                    ? $"{attackerSpell.Name} hits automatically. Save succeeds ({saveTotal} vs DC {saveDc}) so the effect is reduced."
                    : $"{attackerSpell.Name} hits automatically. Save fails ({saveTotal} vs DC {saveDc}).")
        });
    }

    
    [Description("Processes a saving throw for a combatant against a spell or effect. Parameters: characterId (combatant making save), savingThrowType (Might/Agility/Vitality/Wits/Presence), difficultyClass (DC to beat), hasAdvantage (true if advantage), campaignId. Returns JSON with save roll, DC, and success/failure.")]
    public async Task<string> ProcessSavingThrow(
        [Description("The unique character ID of the combatant making the saving throw.")] string characterId,
        [Description("The attribute used for this saving throw. Must be one of: Might, Agility, Vitality, Wits, Presence.")] string savingThrowType,
        [Description("The Difficulty Class (DC) that the saving throw must meet or exceed to succeed. Typical values: Easy=10, Moderate=12, Hard=15, Very Hard=20.")] int difficultyClass,
        [Description("Whether the character has advantage on this saving throw (roll twice, take higher). True if advantage, false otherwise.")] bool hasAdvantage,
        [Description("The unique ID of the campaign where this combat is occurring.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        if (gameState?.CurrentCombat == null)
        {
            return JsonSerializer.Serialize(new SavingThrowResult
            {
                Success = false,
                Message = "",
                Error = "No active combat"
            });
        }

        var character = gameState.CurrentCombat.FindPartyCharacter(characterId);
        if (character == null)
        {
            return JsonSerializer.Serialize(new SavingThrowResult
            {
                Success = false,
                Message = "",
                Error = "Character not found"
            });
        }

        // Get attribute modifier for save
        var saveModifier = 0;
        if (Enum.TryParse<AttributeType>(savingThrowType, true, out var attributeType))
        {
            var attributeValue = character.Attributes[attributeType];
            saveModifier = AttributeCalculator.CalculateModifier(attributeValue);
        }

        // Roll save
        var isSuccess = rulesEngine.ResolveSavingThrow(saveModifier, difficultyClass, hasAdvantage);

        // Calculate the roll total for display (simplified since ResolveSavingThrow returns bool)
        var saveRoll = _random.Next(1, 21); // d20
        var saveTotal = saveRoll + saveModifier;

        // Add to combat log
        gameState.CurrentCombat.CombatLog.Add(new CombatLogEntry
        {
            Round = gameState.CurrentCombat.Round,
            CombatantId = character.Id,
            CombatantName = character.Name,
            ActionType = "SavingThrow",
            Description = $"{character.Name} makes a {savingThrowType} saving throw",
            RollResult = saveTotal
        });

        await stateManager.UpdateCampaignStateAsync(gameState);

        return JsonSerializer.Serialize(new SavingThrowResult
        {
            Success = true,
            CharacterName = character.Name,
            SaveType = savingThrowType,
            SaveRoll = saveRoll,
            SaveModifier = saveModifier,
            TotalSave = saveTotal,
            DifficultyClass = difficultyClass,
            IsSuccess = isSuccess,
            Message = isSuccess ?
                $"Success! Save: {saveTotal} vs DC {difficultyClass}" :
                $"Failure. Save: {saveTotal} vs DC {difficultyClass}"
        });
    }

    [Description("Determines initiative order for all combatants at the start of combat. Parameters: combatantIds (array of all combatant IDs), campaignId. Returns JSON with initiative order sorted from highest to lowest.")]
    public async Task<string> DetermineInitiative(
        [Description("Array of all combatant IDs participating in this combat encounter. Include both player characters and monsters/enemies.")] string[] combatantIds,
        [Description("The unique ID of the campaign where this combat is occurring.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        if (gameState?.CurrentCombat == null)
        {
            return JsonSerializer.Serialize(new InitiativeResult
            {
                Success = false,
                InitiativeOrder = [],
                Message = "",
                Error = "No active combat"
            });
        }

        var initiativeResults = new List<(string Id, string Name, int Initiative)>();
        gameState.CurrentCombat.InitiativeRolls.Clear();

        foreach (var participantId in combatantIds)
        {
            if (string.IsNullOrWhiteSpace(participantId)) continue;

            var character = gameState.CurrentCombat.FindPartyCharacter(participantId);
            if (character != null)
            {
                var initiativeModifier = AttributeCalculator.CalculateModifier(character.Attributes[AttributeType.Agility]);
                var initiativeRoll = rulesEngine.RollInitiative(initiativeModifier);
                character.Initiative = initiativeRoll;
                gameState.CurrentCombat.InitiativeRolls[character.Id] = initiativeRoll;
                initiativeResults.Add((character.Id, character.Name, initiativeRoll));
                continue;
            }

            var monster = gameState.CurrentCombat.FindEnemyMonster(participantId);
            if (monster != null)
            {
                var initiativeModifier = monster.InitiativeBonus;
                var initiativeRoll = rulesEngine.RollInitiative(initiativeModifier);
                var monsterId = monster.Name ?? participantId;
                gameState.CurrentCombat.InitiativeRolls[monsterId] = initiativeRoll;
                initiativeResults.Add((monsterId, monster.Name ?? monsterId, initiativeRoll));
            }
        }

        // Sort by initiative (highest first)
        var sortedInitiative = initiativeResults.OrderByDescending(i => i.Initiative).ToList();
        gameState.CurrentCombat.InitiativeOrder = sortedInitiative.Select(i => i.Id).ToList();
        gameState.CurrentCombat.CurrentTurnIndex = 0;

        await stateManager.UpdateCampaignStateAsync(gameState);

        return JsonSerializer.Serialize(new InitiativeResult
        {
            Success = true,
            InitiativeOrder = sortedInitiative.Select(i => new InitiativeEntry
            {
                CombatantId = i.Id,
                Name = i.Name,
                Initiative = i.Initiative
            }).ToList(),
            CurrentTurn = sortedInitiative.Count != 0 ? sortedInitiative.FirstOrDefault().Name : "",
            Message = $"Initiative order determined. {sortedInitiative.FirstOrDefault()} goes first!"
        });
    }

    [Description("Resolves a special ability, spell, or monster power used by a combatant. Parameters: characterId (user of ability), abilityName (name of ability/non-combat spell), targetIds (array of target combatant IDs), campaignId. Returns JSON with ability effects and results.")]
    public async Task<string> ResolveSpecialAbility(
        [Description("The unique character ID or combatant ID of the entity using the special ability.")] string characterId,
        [Description("The name of the non-damage/utility special ability, spell, or power being used (e.g., 'Blindness', 'Inspire Fear').")] string abilityName,
        [Description("Array of combatant IDs targeted by this ability. Can be empty for self-targeting abilities or single/multiple targets depending on the ability.")] string[] targetIds,
        [Description("The unique ID of the campaign where this combat is occurring.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        if (gameState?.CurrentCombat == null)
        {
            return JsonSerializer.Serialize(new SpecialAbilityResult
            {
                Success = false,
                Message = "",
                Error = "No active combat"
            });
        }

        var userCharacter = gameState.CurrentCombat.FindPartyCharacter(characterId);
        var userMonster = gameState.CurrentCombat.FindEnemyMonster(characterId);

        if (userCharacter == null && userMonster == null)
        {
            return JsonSerializer.Serialize(new SpecialAbilityResult
            {
                Success = false,
                Message = "",
                Error = "Combatant not found"
            });
        }

        // Add to combat log
        var targetNames = targetIds.Select(id => gameState.CurrentCombat.GetParticipantName(id) ?? "Unknown").ToArray();

        var userId = userCharacter?.Id ?? userMonster?.Name ?? characterId;
        var userName = userCharacter?.Name ?? userMonster?.Name ?? characterId;
        gameState.CurrentCombat.NextTurn();
        gameState.CurrentCombat.CombatLog.Add(new CombatLogEntry
        {
            Round = gameState.CurrentCombat.Round,
            CombatantId = userId,
            CombatantName = userName,
            ActionType = "SpecialAbility",
            Description = $"{userName} uses {abilityName} targeting {string.Join(", ", targetNames)}"
        });

        await stateManager.UpdateCampaignStateAsync(gameState);

        // Note: Actual ability resolution would require ability database
        return JsonSerializer.Serialize(new SpecialAbilityResult
        {
            Success = true,
            UserName = userName,
            AbilityName = abilityName,
            Targets = targetNames,
            Message = $"{userName} uses {abilityName}! Resolve ability effects manually or implement ability-specific logic."
        });
    }

    [Description("Ends combat and returns control to the Game Master. On a party victory, awards XP, gold, and loot directly to surviving characters. Default gold and loot are generated from defeated enemies if omitted.")]
    public async Task<string> EndCombat([Description("Your reason for ending the combat. Did it actually play out to a conclusion? What steps lead to the combat ending?")] string justification, [Description("The victor of the combat encounter. Must be one of: Party (players won), Enemies (monsters won), Draw (stalemate or retreat).")] CombatVictor victor, [Description("Object describing rewards from the combat, including XP, Gold amounts and loot items earned by the party.")] CombatRewards rewards,
        [Description("The unique ID of the campaign where this combat occurred.")] string campaignId)
    {
        var gameState = await stateManager.GetCampaignStateAsync(campaignId);
        if (gameState?.CurrentCombat is not { } encounter)
        {
            return JsonSerializer.Serialize(new EndCombatResult
            {
                Success = false,
                Message = "",
                Error = "No active combat"
            });
        }
        Narrative narrative;
        CombatRewards awardedRewards;
        // Settle rewards and close the encounter together before starting any I/O.
        lock (encounter)
        {
            if (!TryEndCombat(encounter, victor, out var message))
            {
                return JsonSerializer.Serialize(new EndCombatResult
                {
                    Success = false,
                    Message = "",
                    Error = message
                });
            }

            var survivors = (from partyMember in encounter.PartyCharacters
                             where partyMember.IsAlive
                             join character in gameState.Characters on partyMember.Id equals character.Id
                             select (PartyMember: partyMember, Character: character)).ToList();

            awardedRewards = victor == CombatVictor.Party && survivors.Count > 0
                ? GetVictoryRewards(rewards, encounter.EnemyMonsters, survivors.Count)
                : new CombatRewards();
            var inventoryAwards = awardedRewards.GetLoot().Select(item =>
            {
                var inventoryItem = JsonSerializer.Deserialize<InventoryItem>(JsonSerializer.Serialize(item))!;
                inventoryItem.Id = Guid.NewGuid().ToString();
                return inventoryItem;
            }).ToList();

            var (goldShare, extraCoins) = Math.DivRem(awardedRewards.Gold, Math.Max(1, survivors.Count));
            for (var index = 0; index < survivors.Count; index++)
            {
                var (partyMember, character) = survivors[index];
                character.CurrentHP = partyMember.CurrentHP;
                character.Gold += goldShare + (index < extraCoins ? 1 : 0);
                character.Experience += awardedRewards.ExperiencePoints;
            }
            for (var index = 0; index < inventoryAwards.Count; index++)
            {
                survivors[index % survivors.Count].Character.Inventory.Add(inventoryAwards[index]);
            }

            var outcome = victor == CombatVictor.Draw ? "Combat ended in a draw." : $"Combat ended. {victor} victorious.";
            var rewardSummary = awardedRewards.AsMarkdown();
            narrative = new Narrative
            {
                CampaignId = campaignId,
                Content = $"{outcome} Reason: {justification}.\nRewards awarded:\n{rewardSummary}",
                Type = "Combat",
                Visibility = NarrativeVisibility.Global,
                AgentType = "Combat",
                Timestamp = DateTime.UtcNow
            };
            gameState.RecentNarratives.Add(narrative);

            var handoff = new StringBuilder();
            handoff.AppendLine($"**{outcome}**");
            handoff.AppendLine("\n## Recent Combat Actions");
            foreach (var entry in encounter.CombatLog.TakeLast(8))
            {
                handoff.AppendLine($"- Round {entry.Round}: {entry.Description}");
            }
            handoff.AppendLine("## Rewards Already Awarded");
            handoff.Append(rewardSummary);

            gameState.PartyCombatRewards.Add(awardedRewards);
            gameState.Metadata["HandoffContext"] = handoff.ToString();
            encounter.Status = CombatStatus.Ended;
            encounter.EndedAt = DateTime.UtcNow;
            gameState.ActiveAgent = "GameMaster";
            gameState.CurrentCombat = null;
        }

        // The state manager saves the finished encounter and the updated characters.
        await stateManager.UpdateCampaignStateAsync(gameState);
        await narrativeRepository.CreateAsync(narrative);

        _ = CampaignVideoNarrative.QueueAsync(
            () => (videoGenerator ?? OpenRouterCampaignVideoGenerator.Instance).GenerateCombatRecapAsync(encounter, campaignId),
            campaignId, "CombatVideo", "Combat", stateManager, narrativeRepository);

        return JsonSerializer.Serialize(new EndCombatResult
        {
            Success = true,
            Victor = victor.ToString(),
            Rewards = awardedRewards,
            Message = "Combat ended. Returning to Game Master.",
            ActiveAgent = "GameMaster"
        });
    }

    private static CombatRewards GetVictoryRewards(CombatRewards? proposed, List<RpgMonster> enemies, int survivorCount)
    {
        var rewards = new CombatRewards
        {
            Gold = Math.Max(0, proposed?.Gold ?? 0),
            ExperiencePoints = Math.Max(0, proposed?.ExperiencePoints ?? 0),
            SimpleLoot = ValidLoot(proposed?.SimpleLoot),
            WeaponsLoot = ValidLoot(proposed?.WeaponsLoot),
            ArmorLoot = ValidLoot(proposed?.ArmorLoot),
            MagicLoot = ValidLoot(proposed?.MagicLoot)
        };

        if (enemies.Count == 0)
        {
            return rewards;
        }

        if (rewards.Gold == 0)
        {
            rewards.Gold = Math.Max(survivorCount, enemies.Sum(enemy => Math.Max(1, enemy.ChallengeRating)));
        }
        if (!rewards.GetLoot().Any())
        {
            rewards.SimpleLoot.AddRange(enemies.Select(enemy => new InventoryItem
            {
                Name = $"{enemy.Name} salvage",
                Description = $"Salvage recovered after defeating {enemy.Name}.",
                Value = Math.Max(1, enemy.ChallengeRating)
            }));
        }
        return rewards;

        static List<T> ValidLoot<T>(List<T>? items) where T : InventoryItem =>
            items?.Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Name) && item.Quantity > 0).ToList() ?? [];
    }

    private static bool TryEndCombat(CombatEncounter encounter, CombatVictor victor, out string message)
    {
        if (encounter.Status != CombatStatus.Active)
        {
            message = "No active combat";
            return false;
        }
        switch (victor)
        {
            case CombatVictor.Party when !encounter.AllEnemiesDefeated():
                message = $"Cannot end combat in favor of {victor}: Not all enemies are defeated.";
                return false;
            case CombatVictor.Enemies when !encounter.AllPartyDefeated():
                message = $"Cannot end combat in favor of {victor}: Not all party members are defeated.";
                return false;
            default:
                message = "";
                return true;
        }
    }
}

public class CombatRewards
{
    [Description("The amount of gold awarded to the party as a reward for winning the combat encounter.")]
    public int Gold { get; set; }
    [Description("The amount of experience points awarded to the party as a reward for winning the combat encounter.")]
    public int ExperiencePoints { get; set; }
    [Description("A list of simple items (non-weapon, non-armor, non-magic) awarded to the party as loot from the combat encounter.")]
    public List<InventoryItem> SimpleLoot { get; set; } = [];
    [Description("A list of weapon items awarded to the party as loot from the combat encounter.")]
    public List<WeaponItem> WeaponsLoot { get; set; } = [];
    [Description("A list of armor items awarded to the party as loot from the combat encounter.")]
    public List<ArmorItem> ArmorLoot { get; set; } = [];
    [Description("A list of magic items awarded to the party as loot from the combat encounter.")]
    public List<MagicItem> MagicLoot { get; set; } = [];

    internal IEnumerable<InventoryItem> GetLoot() =>
        SimpleLoot.Concat<InventoryItem>(WeaponsLoot).Concat(ArmorLoot).Concat(MagicLoot);

    public string AsMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"- Gold: {Gold}");
        sb.AppendLine($"- Experience Points: {ExperiencePoints}");
        if (SimpleLoot.Count != 0)
        {
            sb.AppendLine("- Simple Items:");
            foreach (var item in SimpleLoot)
            {
                sb.AppendLine($"  - {item.Name} x{item.Quantity}");
            }
        }
        if (WeaponsLoot.Count != 0)
        {
            sb.AppendLine("- Weapons:");
            foreach (var item in WeaponsLoot)
            {
                sb.AppendLine($"  - {item.Name} x{item.Quantity}");
            }
        }
        if (ArmorLoot.Count != 0)
        {
            sb.AppendLine("- Armor:");
            foreach (var item in ArmorLoot)
            {
                sb.AppendLine($"  - {item.Name} x{item.Quantity}");
            }
        }
        if (MagicLoot.Count != 0)
        {
            sb.AppendLine("- Magic Items:");
            foreach (var item in MagicLoot)
            {
                sb.AppendLine($"  - {item.Name} x{item.Quantity}");
            }
        }
        return sb.ToString();
    }
}
