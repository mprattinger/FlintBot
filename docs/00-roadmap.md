# FlintBot – Tutorial-Roadmap

Ziel: Einen persönlichen KI-Agenten mit dem **Microsoft Agent Framework (.NET)** Schritt für Schritt selbst bauen – mit Fokus auf den **Harness**: alles, was rund um das Modell passiert (Loop, Kontext, Gedächtnis, Tools, Kanäle, Sicherheit, Beobachtbarkeit, Hosting).

Stand der Technik (Dez. 2026): Agent Framework ist seit April 2026 in Version 1.x stabil (NuGet `Microsoft.Agents.AI`, aktuell 1.5.x). Nachfolger von Semantic Kernel und AutoGen.

## Rahmen

- **Cloud-Modell:** GPT‑6 Luna in Azure Foundry (Deployment `luna`)
- **Lokales Modell:** Qwen über **llama.cpp** (`llama-server`) auf dem eigenen Server, 8‑GB-GPU – OpenAI-kompatible API
- **Hauptkanal:** **Discord** (Bot per Direktnachricht). Später zusätzlich eine eigene Web-Oberfläche.

### Warum Discord (und nicht WhatsApp)
- **Discord:** Bot kostenlos in Minuten angelegt. Verbindung läuft über die Gateway-WebSocket-Verbindung *vom* Server aus → keine öffentliche Adresse, kein Port-Forwarding nötig. Bot darf jederzeit von sich aus schreiben (wichtig für Proaktivität). Buttons eignen sich für Tool-Freigaben, Threads für getrennte Unterhaltungen, Anhänge für Bilder/Dateien.
- **WhatsApp:** Offiziell nur über die WhatsApp Business Cloud API: Meta-Business-Konto, eigene Nummer (nicht die private), öffentlicher HTTPS-Webhook, und außerhalb des 24‑h-Fensters darf der Bot nur kostenpflichtige, freigegebene Vorlagen senden. Zusätzlich ist der Zugang für allgemeine KI-Assistenten seit 2026 rechtlich umstritten (Meta-Sperre, EU-Anordnung zur Wiederherstellung). Inoffizielle Bibliotheken verstoßen gegen die Nutzungsbedingungen und riskieren eine Sperre der eigenen Nummer.
- Dank Kanal-Abstraktion kann WhatsApp (oder Telegram) später als zusätzlicher Adapter dazukommen – optionales Zusatzkapitel.

## Leitprinzipien

1. **Jedes Kapitel endet mit einem lauffähigen FlintBot.** Kleine Schritte, immer grün.
2. **Erst verstehen, dann abstrahieren.** Wo das Framework „Magie“ macht, bauen wir es einmal von Hand nach (z. B. den Tool-Loop), danach nutzen wir die Framework-Variante.
3. **Modell-unabhängig von Tag 1.** Alles läuft gegen `IChatClient` (Microsoft.Extensions.AI).
4. **Kanal-unabhängig.** Der Agent weiß nicht, ob die Nachricht aus der CLI, Discord oder dem Web kommt. Kanäle sind austauschbare Adapter.
5. **Wir besitzen den Verlauf.** Chat Completions statt serverseitig gespeicherter Threads – Kontext, Kompaktierung und Persistenz sind *unser* Harness-Code.
6. **Sicherheit ist kein Kapitel am Ende**, sondern wird ab den ersten Tools mitgedacht. Besonders wichtig, sobald FlintBot über Discord erreichbar ist.

## Architektur-Zielbild

```
     ┌──────────────────── Kanäle (Adapter) ────────────────────┐
     │   CLI (REPL)    │   Discord-Bot   │   Web   │ (WhatsApp…) │
     └────────────────────────┬─────────────────────────────────┘
                              │  eingehende Nachricht (User, Kanal, Text, Anhänge)
                    ┌─────────▼─────────┐
                    │   FlintBot Host   │  .NET Worker/ASP.NET Core, DI, Scheduler
                    └─────────┬─────────┘
   ┌──────────────────────────▼──────────────────────────────┐
   │                       HARNESS                             │
   │  Nutzer-Allowlist · Session-Store · Kontext-Builder       │
   │  Kompaktierung · Langzeit-Gedächtnis · Tool-Registry      │
   │  Approvals · Middleware (Logging, Kosten, Guardrails)     │
   │  OpenTelemetry                                            │
   └──────────────────────────┬──────────────────────────────┘
                    ┌─────────▼─────────┐
                    │  AIAgent (MAF)    │  ChatClientAgent
                    └─────────┬─────────┘
                    ┌─────────▼─────────┐
                    │  Modell-Router    │  IChatClient
                    └────┬─────────┬────┘
           Azure Foundry            llama-server (eigener Server)
           GPT-6 Luna               Qwen, OpenAI-kompatibel
```

## Kapitelplan

### Teil A – Fundament
| # | Kapitel | Was du lernst |
|---|---------|----------------|
| 01 | **Hallo FlintBot** | Solution-Struktur, Foundry-Deployment, Secrets, `IChatClient` → `ChatClientAgent`, Streaming, Session, erste REPL |
| 02 | **Unter der Haube: der Agent-Loop von Hand** | Was ein Agent wirklich ist: Nachrichtenliste, Rollen, Tool-Call → Tool-Result → nächster Call. Eigener Mini-Loop ohne Framework |
| 03 | **Tools** | `AIFunctionFactory`, gute Tool-Beschreibungen, Fehler als Tool-Ergebnis, Tool-Registry, Human-in-the-Loop-Approval |
| 04 | **Sessions & Persistenz** | Session serialisieren, in SQLite speichern, Unterhaltungen fortsetzen, eine Session pro Nutzer/Thread |
| 05 | **Der erste Kanal: Discord** | Kanal-Abstraktion (`IChannel`), Discord-Bot als Worker-Service, Nutzer-Allowlist, lange Antworten aufteilen (2000-Zeichen-Limit), Tipp-Indikator statt Streaming, CLI und Discord parallel, Docker auf dem Server |

### Teil B – Der Harness
| # | Kapitel | Was du lernst |
|---|---------|----------------|
| 06 | **Middleware** | Agent-/Function-/ChatClient-Middleware: Logging, Token- & Kostenzählung, Guardrails, Retry |
| 07 | **Observability** | OpenTelemetry, Traces für jeden Lauf und Tool-Call, Aspire-Dashboard |
| 08 | **Kontext-Engineering** | System-Prompt dynamisch zusammenbauen (Datum, Nutzerprofil, Kanal), Context Provider, Kontextfenster-Budget, Kompaktierung durch Zusammenfassen |
| 09 | **Langzeit-Gedächtnis** | Fakten extrahieren & speichern, Embeddings, semantische Suche, Erinnern vs. Vergessen |
| 10 | **MCP** | Externe MCP-Server als Tools einbinden; eigenen MCP-Server bauen (z. B. Shelly/PV aus dem Home-System) |
| 11 | **Lokales Modell & Modell-Router** | Qwen über llama-server einbinden, Grenzen eines 8‑GB-Modells (Kontext, Tool-Calling-Qualität), Routing nach Aufgabe/Kosten/Datenschutz, Fallback wenn der Server aus ist |
| 12 | **Evals** | Testfälle für Agentenverhalten, Regressionstests, Luna vs. Qwen vergleichen |

### Teil C – Ausbau
| # | Kapitel | Was du lernst |
|---|---------|----------------|
| 13 | **Proaktivität** | Scheduler/Hintergrundjobs: FlintBot schreibt dir selbst auf Discord (Erinnerungen, Tagesbriefing, Alarme) |
| 14 | **Discord ausreizen** | Buttons für Tool-Freigaben, Threads als Sessions, Slash-Commands (`/neu`, `/modell`, `/vergiss`), Bilder & Dateien, Sprachnachrichten (Speech-to-Text) |
| 15 | **Web-Oberfläche** | ASP.NET Core API + Blazor-Frontend als zweiter Kanal: Chat, Sessions, Gedächtnis ansehen/bearbeiten, Tool-Approvals |
| 16 | **Sicherheit** | Prompt Injection (v. a. über Tool-Ergebnisse), Tool-Berechtigungen, Secrets, Audit-Log |
| 17 | **Workflows & Multi-Agent** | Graph-Workflows, Spezialisten-Agenten, Übergaben |
| + | *Optional: weiterer Messenger* | WhatsApp (Business Cloud API) oder Telegram als zusätzlicher Adapter – zeigt, wie gut die Kanal-Abstraktion trägt |

## Vorschau: Qwen über llama.cpp einbinden (Kap. 11)

`llama-server` spricht die OpenAI-API, also reicht der normale OpenAI-Client mit eigener Base-URL:

```csharp
using System.ClientModel;
using OpenAI;
using Microsoft.Extensions.AI;

IChatClient qwen = new OpenAIClient(
        new ApiKeyCredential("none"),               // oder --api-key des Servers
        new OpenAIClientOptions { Endpoint = new Uri("http://<server>:8080/v1") })
    .GetChatClient("qwen")                          // Modellname laut Server
    .AsIChatClient();
```

Wichtig für Tools: `llama-server` muss mit **`--jinja`** gestartet werden, sonst gibt es kein OpenAI-kompatibles Tool-Calling.

## Repo-Struktur (wächst mit)

```
FlintBot/
  docs/                         Tutorial-Kapitel
  src/
    FlintBot.Core/              Agent-Fabrik, Harness, Tools, Optionen
    FlintBot.Cli/               REPL zum Entwickeln
    FlintBot.Host/              (ab Kap. 05) Worker mit Kanälen, später ASP.NET Core
    FlintBot.Channels.Discord/  (ab Kap. 05)
  tests/
    FlintBot.Tests/             (ab Kap. 03)
    FlintBot.Evals/             (ab Kap. 12)
```

## Offene Entscheidungen
Derzeit keine.

## Getroffene Entscheidungen
- Discord-Bibliothek: **Discord.Net** (stabil, weit verbreitet; NetCord ist noch Beta) – Begründung in Kapitel 05
