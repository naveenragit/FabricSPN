# FabricSPN

## Purpose

FabricSPN is a **standalone .NET 9 Web API + Teams bot** that lets you publish
a Microsoft Fabric data agent to Microsoft Teams while authenticating to
Foundry and Fabric with **a single service principal** instead of the
signed-in user.

Every request — whether it arrives from `/api/agent` or from a Teams user via
`/api/messages` — is forwarded to Foundry under **one app identity**, so
Fabric also sees that same SPN. This is the inverse of an On-Behalf-Of (OBO)
flow where Fabric would see the end-user and Row-Level Security would apply
per user.

Use this project when:

- You want a Fabric data agent in Teams **without** publishing the Foundry
  agent through Copilot Studio / Foundry's own Teams channel.
- You're OK with a single shared identity reaching Fabric (no per-user RLS).
- You need an HTTP service-to-service backend that talks to Fabric.

Two surfaces are exposed:

| Endpoint              | Caller                                       | Auth                                  |
| --------------------- | -------------------------------------------- | ------------------------------------- |
| `POST /api/agent`     | Any HTTP client / test harness               | Anonymous (lock down with network or `[Authorize]`) |
| `POST /api/messages`  | Azure Bot Service / Microsoft Teams channel  | Bot Connector token (validated by SDK) |

> ⚠️ **Fabric data agent requires a service principal** — managed identities
> are **not** supported (per [Microsoft Learn](https://learn.microsoft.com/fabric/data-science/data-agent-service-principal)).
> KQL-backed data agents also don't yet support SPN auth.

> ⚠️ **Security implication**: Fabric will see the service principal, not the
> end user. RLS predicates that key off `USER_NAME()` / UPN **will not apply**.
> Either grant the SP broad Fabric access and enforce row filtering yourself
> (e.g. pass `repCode` as part of the question), or use Fabric predicates that
> key off a value you inject.

## End-to-end setup (quick checklist)

High-level steps to go from zero to "I can chat with the bot in Teams".
Each bullet has more detail below or in the [Make it a Teams bot](#make-it-a-teams-bot-end-to-end-spn-passthrough) section.

**A. Two Entra app registrations**

- **Fabric SPN** — your existing app with Fabric access. Make sure it has a client secret.
- **Bot app** — new, separate. Single-tenant. Add a client secret. No API permissions needed.

**B. Foundry**

- Grant the **Fabric SPN** *Azure AI User* on the Foundry project.
- Open the Fabric connection in Foundry → set **Authentication = Microsoft Entra ID identity passthrough**.

**C. Azure Bot resource**

- Create an **Azure Bot**, App type = *Single Tenant*, App ID = **Bot app** (not the Fabric SPN).
- Messaging endpoint = `https://<fabricspn-host>/api/messages`.
- Enable the **Microsoft Teams** channel.
- Do **not** add an OAuth Connection Setting — FabricSPN doesn't use user tokens.

**D. Host FabricSPN (App Service or Container Apps)**

- `AZURE_TENANT_ID` / `AZURE_CLIENT_ID` / `AZURE_CLIENT_SECRET` = **Fabric SPN** creds.
- `Bot__MicrosoftAppId` / `Bot__MicrosoftAppPassword` / `Bot__MicrosoftAppTenantId` / `Bot__MicrosoftAppType=SingleTenant` = **Bot app** creds.
- `Foundry__ProjectEndpoint`, plus `Foundry__AgentName` *or* `Foundry__FabricConnectionId`.

**E. Teams manifest**

- Copy [`teams-manifest/manifest.json`](teams-manifest/manifest.json) as a starting point.
- Set `bots[0].botId` (and the top-level `id`) to the **Bot app** client ID.
- Generate a fresh manifest `id` GUID (any new GUID is fine; it identifies the Teams app package, not the bot).
- **Remove** the `webApplicationInfo` block (no SSO needed).
- `validDomains` = your FabricSPN host.
- Zip + sideload in Teams.

**F. Smoke test**

- `POST https://<host>/api/agent { "question": "..." }` should return an answer → SPN → Foundry → Fabric chain is working.
- Then chat with the bot in Teams → same chain via `/api/messages`.

## Project layout

```
FabricSPN/
├── FabricSPN.sln
├── Dockerfile
├── .gitignore
├── README.md
└── src/
    ├── FabricSPN.csproj
    ├── Program.cs
    ├── web.config                  # IIS InProcess hosting
    ├── appsettings.json            # placeholders
    ├── appsettings.example.json    # annotated reference
    ├── Controllers/
    │   └── AgentController.cs      # POST /api/agent
    ├── Bot/
    │   ├── BotController.cs        # POST /api/messages
    │   └── FabricSpnBot.cs         # TeamsActivityHandler → IFoundryAgentService
    ├── Models/
    │   ├── AgentRequest.cs
    │   └── AgentResponse.cs
    └── Services/
        ├── IFoundryTokenProvider.cs
        ├── FoundryTokenProvider.cs # DefaultAzureCredential
        ├── IFoundryAgentService.cs
        └── FoundryAgentService.cs  # v2 Responses API client
```

## Prerequisites

1. An **Azure AI Foundry project** with a deployed model and a Fabric
   data-agent connection configured for **identity passthrough** (so the
   caller's SPN token is forwarded to Fabric — *not* the connection's own
   stored credentials).
2. **One service principal** (Entra app registration with a client secret or
   certificate) granted ALL of:
   - **Azure AI User / Developer** on the Foundry project.
   - **Member** (or Contributor) on the Fabric workspace hosting the data agent.
   - **Read** on every data source attached to the data agent.
   - Tenant setting **“Service principals can use Fabric APIs”** enabled.
3. To expose this as a Teams bot, an **Azure Bot resource** (single-tenant
   typed) registered against either the same SPN or a dedicated bot Entra app
   — see the Teams Bot section below.

## Configuration

Edit `src/appsettings.json` (or set env vars — env vars win):

| Key                                    | Env var                              | Required | Notes |
| -------------------------------------- | ------------------------------------ | -------- | ----- |
| `Foundry:ProjectEndpoint`              | `Foundry__ProjectEndpoint`           | yes      | `https://<acct>.services.ai.azure.com/api/projects/<project>` |
| `Foundry:ModelDeploymentName`          | `Foundry__ModelDeploymentName`       | when no `AgentName` | e.g. `chat4o` |
| `Foundry:FabricConnectionId`           | `Foundry__FabricConnectionId`        | for Fabric tool | full ARM ID |
| `Foundry:AgentName`                    | `Foundry__AgentName`                 | optional | use a pre-configured agent |
| `Foundry:ApiVersion`                   | `Foundry__ApiVersion`                | no       | default `2025-05-15-preview` |
| `Foundry:ResponseTimeoutSeconds`       | `Foundry__ResponseTimeoutSeconds`    | no       | default `180` |

For service-principal auth, set:

```
AZURE_TENANT_ID=<tenant guid>
AZURE_CLIENT_ID=<sp app id>
AZURE_CLIENT_SECRET=<sp secret>
```

For local dev you can `az login` as the SPN — `DefaultAzureCredential` picks it
up. **Managed Identity is NOT a substitute here** because the Fabric data
agent does not currently accept managed-identity tokens.

### Bot Framework / Teams

When you expose `/api/messages`, also set (root keys *or* a `Bot` section):

| Key                       | Env var                       | Required | Notes |
| ------------------------- | ----------------------------- | -------- | ----- |
| `Bot:MicrosoftAppType`    | `Bot__MicrosoftAppType`       | yes | `SingleTenant` recommended |
| `Bot:MicrosoftAppId`      | `Bot__MicrosoftAppId`         | yes | Bot's Entra app (client) ID |
| `Bot:MicrosoftAppPassword`| `Bot__MicrosoftAppPassword`   | yes | Bot's client secret |
| `Bot:MicrosoftAppTenantId`| `Bot__MicrosoftAppTenantId`   | yes for SingleTenant | tenant GUID |

## Handling secrets

Two secrets are required at runtime: the **Fabric SPN client secret**
(`AZURE_CLIENT_SECRET`) and the **Bot app password** (`Bot:MicrosoftAppPassword`).
Never put either in `appsettings.json`, never commit them, and never bake them
into a Docker image.

### Local development — `dotnet user-secrets`

`appsettings.json` ships with empty placeholders. For local runs, store
secrets in the .NET *user-secrets* store (a JSON file in your user profile,
outside the repo — only loaded in the `Development` environment):

```pwsh
cd src
dotnet user-secrets init                     # one-time, adds <UserSecretsId> to .csproj
dotnet user-secrets set "AZURE_TENANT_ID"          "<tenant-guid>"
dotnet user-secrets set "AZURE_CLIENT_ID"          "<fabric-spn-client-id>"
dotnet user-secrets set "AZURE_CLIENT_SECRET"      "<fabric-spn-secret>"
dotnet user-secrets set "Foundry:ProjectEndpoint"  "https://<acct>.services.ai.azure.com/api/projects/<proj>"
dotnet user-secrets set "Foundry:FabricConnectionId" "/subscriptions/.../connections/<name>"
dotnet user-secrets set "Bot:MicrosoftAppId"       "<bot-app-id>"
dotnet user-secrets set "Bot:MicrosoftAppPassword" "<bot-app-secret>"
dotnet user-secrets set "Bot:MicrosoftAppTenantId" "<tenant-guid>"
```

Alternative for local dev only: `az login` as the SPN, then unset
`AZURE_CLIENT_SECRET` so `DefaultAzureCredential` falls back to the Azure
CLI credential. You still need the Bot password in user-secrets if you're
exercising `/api/messages` locally.

### Production on Azure — Key Vault + Managed Identity

The recommended pattern is:

1. **Create a Key Vault** and add the two secrets:
   - `FabricSpn-ClientSecret`
   - `Bot-AppPassword`

2. **Enable a system-assigned managed identity** on the App Service /
   Container App that hosts FabricSPN (this MI is used **only** to read
   secrets from Key Vault — it is *not* the identity that talks to Fabric;
   that's still the Fabric SPN, per the Prerequisites section).

3. **Grant the managed identity** the `Key Vault Secrets User` role on the
   vault (RBAC mode), or a `get`/`list` secret access policy (legacy mode).

4. **Reference the secrets from app settings** so the platform fetches them
   at startup and exposes them as plain env vars to your process:

   App Service / Container Apps app setting value:
   ```
   @Microsoft.KeyVault(SecretUri=https://<vault>.vault.azure.net/secrets/FabricSpn-ClientSecret/)
   ```

   Set these app settings to Key Vault references:
   - `AZURE_CLIENT_SECRET` → `FabricSpn-ClientSecret`
   - `Bot__MicrosoftAppPassword` → `Bot-AppPassword`

   Keep the non-secret values (`AZURE_TENANT_ID`, `AZURE_CLIENT_ID`,
   `Bot__MicrosoftAppId`, `Bot__MicrosoftAppTenantId`, `Foundry__*`) as
   plain app settings.

5. **Verify on App Service**: the Configuration blade should show a green
   "Key Vault Reference" badge next to each secret. A red "X" means the MI
   can't read the secret — usually a missing role assignment.

> Why not use the App Service managed identity to talk to Fabric directly?
> Because the Fabric data agent **does not accept managed-identity tokens**
> today (see Prerequisites). You must still use the Fabric SPN's client
> secret for outbound calls — Key Vault is just the safe place to keep it.

### Docker / Container Apps

When running outside Azure (`docker run`), pass the secrets in via `-e`
flags from your local shell — *don't* hard-code them in the Dockerfile or
`docker-compose.yml`:

```pwsh
docker run -p 8080:8080 `
  -e AZURE_TENANT_ID=$env:AZURE_TENANT_ID `
  -e AZURE_CLIENT_ID=$env:AZURE_CLIENT_ID `
  -e AZURE_CLIENT_SECRET=$env:AZURE_CLIENT_SECRET `
  -e Bot__MicrosoftAppPassword=$env:Bot__MicrosoftAppPassword `
  fabricspn:latest
```

On Container Apps, prefer **secret references**: define a Container Apps
*secret* sourced from Key Vault (`secretRef` with `keyVaultUrl` +
`identity`), then map it into an env var on the container.

### Rotation

- Rotating the **Fabric SPN secret**: update the Key Vault secret version;
  App Service / Container Apps will pick up the new value on the next
  setting reload (or restart the app). No code change required.
- Rotating the **Bot password**: same — Key Vault new version, app restart.
- The PowerShell test scripts pull `AZURE_CLIENT_SECRET` from your local
  env, so re-export it after rotation before re-running them.

## Run locally

```pwsh
cd FabricSPN/src
dotnet run
```

Swagger UI: <http://localhost:5000/swagger>

Smoke test:

```pwsh
curl -X POST http://localhost:5000/api/agent `
  -H "Content-Type: application/json" `
  -d '{ "question": "How many accounts are in the dataset?" }'
```

## Deploy

### Docker

```pwsh
cd FabricSPN
docker build -t fabricspn:latest .
docker run -p 8080:8080 `
  -e AZURE_TENANT_ID=... -e AZURE_CLIENT_ID=... -e AZURE_CLIENT_SECRET=... `
  -e Foundry__ProjectEndpoint=https://acct.services.ai.azure.com/api/projects/proj `
  -e Foundry__FabricConnectionId=/subscriptions/.../connections/myFabric `
  fabricspn:latest
```

### Azure App Service (recommended)

1. Create a Linux App Service running .NET 9.
2. In the app settings, set the SPN env vars and the `Foundry__*` keys:
   - `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`
   - `Foundry__ProjectEndpoint`, `Foundry__FabricConnectionId`, etc.
3. Make sure the SPN has the access listed in **Prerequisites** above.
4. Publish:

   ```pwsh
   cd FabricSPN/src
   dotnet publish -c Release -o ./publish
   # then deploy ./publish via az webapp deploy / GitHub Actions / azd, etc.
   ```

### Azure Container Apps

Use the included `Dockerfile`, push to ACR, deploy as a container app, and set
the same `AZURE_*` + `Foundry__*` env vars on the container app.

## Endpoints

| Method | Path             | Description                                  |
| ------ | ---------------- | -------------------------------------------- |
| POST   | `/api/agent`     | Runs the agent for `{ question, conversationId? }` |
| POST   | `/api/messages`  | Bot Framework / Teams channel endpoint       |
| GET    | `/health`        | Liveness probe                               |
| GET    | `/swagger`       | Swagger UI (Development only)                |

Sample response:

```json
{
  "status": "completed",
  "correlationId": "8c1d2e3f4a5b",
  "conversationId": "conv_abc123",
  "responseId": "resp_xyz789",
  "assistantAnswer": "There are 1,247 accounts...",
  "toolEvidence": [
    { "itemId": "tool_...", "type": "fabric_dataagent_preview_call", "status": "completed" }
  ]
}
```


## Make it a Teams bot (end-to-end SPN passthrough)

This wires the Teams channel -> FabricSPN -> Foundry agent -> Fabric data agent
so a single service principal flows the entire way.

### 1. Service principal (the *Foundry/Fabric* SPN)

Create or reuse one Entra app registration with a **client secret** (managed
identity is not accepted by the Fabric data agent).

Grant it:

- **Azure AI User / Developer** on the Foundry project.
- **Member** on the Fabric workspace hosting the data agent.
- **Read** on every data source the agent uses.
- Tenant admin must enable **"Service principals can use Fabric APIs"** (Fabric
  Admin Portal -> Tenant settings) and add the SPN to the allowed security
  group.

Set its credentials as `AZURE_TENANT_ID` / `AZURE_CLIENT_ID` /
`AZURE_CLIENT_SECRET` on the FabricSPN App Service / Container App.

### 2. Foundry Fabric connection

In the Foundry project, on the Fabric data-agent connection, set
**Authentication = Microsoft Entra ID identity passthrough** (so Foundry
forwards the caller's SPN identity to Fabric instead of using its own).

### 3. Azure Bot resource

Create an **Azure Bot** (SDK v4, SingleTenant). This typically uses a
**second** Entra app (the *bot* app) -- it only authenticates the Bot
Connector channel and is unrelated to the Fabric SPN.

- Messaging endpoint: `https://<your-fabricspn-host>/api/messages`
- Add the **Microsoft Teams** channel.
- Copy the bot app id / secret / tenant id into the `Bot__*` env vars on
  FabricSPN.

### 4. Teams app manifest

Author a Teams manifest (mirror the layout in [`teams-manifest/manifest.json`](teams-manifest/manifest.json))
and set `bots[0].botId` to the **bot** Entra app ID. Sideload the `.zip` in
Teams to chat with it.

### Identity flow at runtime

```
Teams user  ->  Azure Bot Service  ->  POST /api/messages (FabricSPN)
                                       |
                                       v
                              IFoundryAgentService
                                       |  acquires SPN token (https://ai.azure.com/.default)
                                       v
                              POST /openai/responses  (Foundry)
                                       |  Fabric tool with "identity passthrough"
                                       v
                              Fabric data agent
                                       |  bearer = same SPN, scope https://analysis.windows.net/powerbi/api/.default
                                       v
                              Fabric workspace / Lakehouse / Warehouse
```
