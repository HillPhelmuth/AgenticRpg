# AgenticRpg

An AI-driven, agent-based RPG platform for character creation, campaign management, and collaborative storytelling.

## Highlights
- Multi-campaign support with turn-based gameplay.
- Agent-orchestrated narrative, combat, and character workflows.
- Startup menu now limits visible campaigns to those you own or add via invitation code.
- Startup menu supports confirmed deletion of your characters and owned campaigns.
- Campaign API endpoints enforce ownership using authenticated user claims.

## Solution Layout
- AgenticRpg: ASP.NET Core host with API endpoints and SignalR hub.
- AgenticRpg.Client: Blazor WebAssembly client UI.
- AgenticRpg.Core: Core models, repositories, agents, and services.
- AgenticRpg.Components: Shared UI components.

## Running Locally
1. Install the .NET 11 SDK (11.0.100 or later) and a version of Visual Studio that supports .NET 11 if using the IDE.
2. Configure app settings for Cosmos DB and OpenAI/OpenRouter keys in appsettings.json.
3. Run the ASP.NET Core host project.
4. Open the client in a browser and sign in.

All projects target `net11.0`. Deployment hosts must provide the .NET 11 ASP.NET Core runtime; deploy the host and matching WebAssembly assets together.

## Testing
1. Set evaluation model credentials via configuration or environment variables.
	- OpenAI: `OpenAI:ApiKey` and `OpenAI:EvaluationModel` (example: `openai/gpt-4o`).
	- OpenRouter: `OpenRouter:ApiKey` and `OpenAI:EvaluationModel` (example: `gpt-4o`).
	- Optional agent model override: `OpenAI:Model`.
2. Run integration tests:
	- `dotnet test AgenticRpg.IntegrationTests/AgenticRpg.IntegrationTests.csproj`
3. Tests skip automatically when evaluation credentials are missing.

## Authentication Notes
- The Blazor client requests access tokens using AzureAd:DefaultScopes.
- Ensure the App Registration exposes the scope api://<ClientId>/access_as_user and that the client is granted access.
