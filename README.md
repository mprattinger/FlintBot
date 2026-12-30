# FlintBot

Ein persönlicher KI-Agent, gebaut mit dem **Microsoft Agent Framework (.NET)** – Schritt für Schritt als Tutorial. Der Fokus liegt auf dem **Harness**: alles rund um das Modell (Agent-Loop, Kontext, Gedächtnis, Tools, Kanäle, Sicherheit, Observability, Hosting).

- **Modelle:** GPT‑6 Luna (Azure Foundry), später Qwen lokal über llama.cpp
- **Kanäle:** CLI, Discord, später Web-Oberfläche

## Tutorial

| #   | Kapitel                                                                    | Status   |
| --- | -------------------------------------------------------------------------- | -------- |
| –   | [Roadmap](docs/00-roadmap.md)                                              | –        |
| 01  | [Hallo FlintBot](docs/01-hallo-flintbot.md)                                | erledigt |
| 02  | [Unter der Haube: der Agent-Loop von Hand](docs/02-agent-loop-von-hand.md) | erledigt |
| 03  | [Tools richtig bauen](docs/03-tools.md)                                    | erledigt |
| 04  | [Sessions & Persistenz](docs/04-sessions-und-persistenz.md)                | erledigt |
| 05  | [Der erste Kanal: Discord](docs/05-discord.md)                             | offen    |

Jedes Kapitel endet mit einem lauffähigen Stand. Tipp: Nach jedem Kapitel einen Git-Tag setzen (`git tag kapitel-01`), dann lässt sich jeder Zwischenstand wieder auschecken.
