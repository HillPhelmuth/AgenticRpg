# Tasks

## 2026-11-24
- [x] Upgrade all application, library, utility, and test projects to .NET 11 and align framework packages, CI, and documentation. Verified Visual Studio build, Release solution/utility builds, host/client publish, and 193 passing regression tests (one opt-in browser host skipped). Standalone integration build remains blocked by the pre-existing AI package downgrade noted below.

## 2026-03-14
- [x] Update character creation wizard and cleric/paladin spell prompt lists to include all level 1 spells from the JSON data files.
- [x] Shorten character creation wizard and cleric/paladin spell prompt descriptions to single-sentence summaries.

## 2026-03-15
- [x] Remove all spell objects with `-REMOVE` in `Id` from `AgenticRpg.Core/Data/RpgWizardSpellList.json`.
- [x] Add a handoff guidance markdown table for CharacterManager, ShopKeeper, and Combat in `AgenticRpg.Core/Agents/Tools/GameMasterTools.Handoff.cs`.
- [x] Implement campaign status derivation and distinguish join, leave, and disconnect handling for multiplayer campaigns.

## 2026-03-18
- [x] Add an icon-only modify-world button to startup menu world cards that navigates to campaign world editing.

## 2026-03-27
- [x] Compact WorldDetails cards to preview 3-4 lines with per-card expand/collapse.
- [x] Add startup menu delete confirmations for owned characters and campaigns.
- [x] Implement the OpenRouter video generation service wrapper in `AgenticRpg.Core/Services/OpenRouterVideoGenService.cs`.

## 2026-03-07
- [x] Add responsive styling for the home page in `AgenticRpg.Client/Pages/Home.razor.css`.

## 2026-03-09
- [x] Add a general campaign video prompt template in `AgenticRpg.Core/Services/VideoGenService.cs`.

## 2026-03-03
- [x] Stream agent responses token-by-token from AI agents through SignalR to Game, Character Creation, and Campaign Creation chat views.

## 2026-03-05
- [x] Remove agent response `ResponseFormat` from primary output path, stream plain text tokens, and deliver suggested actions through a separate SignalR event.
- [x] Remove legacy JSON-output instruction from Character Creation agent and normalize any legacy structured responses to plain text before sending to clients.

## 2026-02-28
- [x] Update `Roll12Style.scss` selectors/structure to match `DieRoller.razor` (`dice12content`, `die12`, `face-*`, and `rolling`/`stopped`).

## 2026-02-14
- [x] Update agent tool classes to implement `IAITools` and switch agent `GetTools()` to use `GetAvailableTools()`.

## 2026-02-12
- [x] Allow `AgenticRpg.IntegrationTests` access to `AgenticRpg.Core` internals (add `InternalsVisibleTo`).
- [x] Add recorded thread evaluation support and scenarios.

## 2026-02-11
- [x] Generate and attach primary quest during campaign creation.
- [x] Move primary quest generation to server-side campaign creation.

## 2026-02-10
- [x] Create AgenticRpg.IntegrationTests with agent evaluation coverage using Microsoft.Extensions.AI.Evaluation.
- [x] Add evaluation scoring thresholds (intent/task >= 3; tool pass/fail).

## 2026-02-08
- [x] Redesign WorldDetails layout to mirror character sheet styling with paged navigation.

## 2026-02-06
- [x] Refactor agent handoff handling and challenge rating parsing cleanup in AgenticRpg.Core.

## 2026-01-31
- [x] Compact the model dropdown with in-panel filtering and transient popup messages.
- [x] Limit StartupMenu campaign visibility to owner or invitation code.
- [x] Enforce campaign ownership in API endpoints.
- [x] Send access tokens on client API calls.
- [x] Align API base address to same origin.

## 2026-02-01
- [x] Cache TTS audio in blob storage by `messageId` to avoid regenerating speech for repeated sends.

## 2026-02-04
- [x] Make `RedirectToLogin.razor` force a full-page navigation to `Account/Login?redirectUri=/` (equivalent to clicking the `Login.razor` link).
- [x] Move model selection into a top-right menu modal on Character/Campaign/Game pages and remove it from StartupMenu.
- [x] Centralize modal and menu button styles using CSS variables in app.css.
- [x] Move Login component from MainLayout to RpgModalMenu and style consistently with app theme.

## 2026-01-29
- [x] Add PCM audio JS interop for text-to-speech playback.
- [x] Stream TTS audio from server to client via SignalR for Game chat.

## 2026-01-27
- Add DI/logging to `AgenticRpg.DevUtility` (create `ServiceCollection` and `ILoggerFactory` in `Program.cs`).

## 2026-01-23
- [x] Trigger combat video generation in `EndCombat` without blocking the combat completion response.

## 2026-01-21
- [x] Refactor `CharacterManagerTools.GetMaxSpellLevelForCharacterLevel` to use a mathematical calculation instead of a hardcoded level table.

## 2026-01-19
- Refactor CombatTools dice roll and combat-attack helpers to reduce duplication and simplify attack flows.
- [x] Refactor CharacterLevelUpTools into character manager with updated level-up rules and management tools.

## 2025-12-21
- Update `InventoryItem` references to support polymorphic item types (`WeaponItem`, `ArmorItem`), including equipped slot typing and JSON serialization.

## 2025-12-22
- Make `Character.ArmorClass` a calculated property (base 10 + Agility modifier + armor/shield bonuses) and remove all direct setters; align `ArmorClassBonus` handling and legacy conversion.
- Split `ItemList.json` into `ItemList.json` (non-weapon/non-armor), plus new `WeaponList.json` and `ArmorList.json` using typed properties; update loader to merge all lists.
- Refactor economy tool DTOs to use `InventoryItem` / `WeaponItem` / `ArmorItem` (remove redundant `ShopItem` and `ItemDetailInfo`).
- Update spell and item data to support `MagicEffect` and `MagicItem` (migrate `ClericSpellList.json`/`WizardSpellsList.json`, add `MagicItemList.json`, and embed resources).

## Discovered During Work
- 2026-11-24: The locally ignored `AgenticRpg.IntegrationTests.csproj` pins Microsoft.Extensions.AI and its evaluation packages to 10.3.0, below the core project's required 10.10.0, preventing its standalone restore/build (NU1605). Its .NET 11 migration is local-only because the project file is ignored.
- 2026-11-24: Restore/publish reports NU1902/NU1903 for transitive `System.Security.Cryptography.Pkcs` 10.0.10; dependency remediation remains separate from the framework upgrade.

## 2026-01-18
- [x] Refactor agent instructions to use prompt templates and context variables across all agents.
- [x] Split agent context prompts into distinct template variables.

## 2026-01-01
- [x] Fix dice rolling multi-window flow: `RollDiceHubService.RequestDiceRoll` must honor `numberOfRollWindows` and not return until each window has submitted a result.
- [x] Reduce noisy dice-roll server logs: missing modal reference in `GameHub.SubmitDiceRollResult` is now logged at Debug (common when multiple clients receive the same broadcast).
- [x] Fix agent-triggered dice roll deadlock: submit dice results over a separate SignalR connection so `SubmitDiceRollResult` can run while the original hub invocation is still in-flight.

## 2026-01-04
- [x] Refactor RPG combat tools and encounter model: remove `CombatEncounter.Combatants`, use `PartyCharacters` + `EnemyMonsters` (`RpgMonster`), generate monsters via `DndMonsterService`, and split combat attack tools into player→monster and monster→player.

## 2026-01-05
- [x] Add model dropdown text filter on StartupMenu (filter models as user types).

## 2026-01-08
- [x] Share `AgentThread` instances by scope (session/campaign) and `AgentType` so all requests use the same chat history.
- [x] Fix AI tool duplication across messages: ensure `RawRepresentationFactory` returns a fresh `ChatCompletionOptions` instance per request so tool definitions don"t accumulate.

## Discovered During Work
- (Fixed) Build failures due to ambiguous `IAgentThreadStore` namespace resolution; resolved by fully-qualifying in `BaseGameAgent`.

## 2026-01-09
- [x] Refactor spell attacks to auto-hit and use monster saving throws to reduce damage/debuffs by half.
- [x] Fix multiplayer lobby start sync: ensure cached `GameState` is hydrated with full campaign characters before broadcasting state updates; fix Cosmos game-state lookup by `CampaignId`.
- [x] Preserve multiplayer ready states on rejoin: `JoinCampaign` no longer resets `PlayerReadyStatuses` for existing players.
- [x] Target dice-roll prompts to the acting player: include `PlayerId` on dice-roll requests and ignore non-matching requests client-side (including spell save prompts).
