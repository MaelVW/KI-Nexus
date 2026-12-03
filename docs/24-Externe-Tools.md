# Externe Tools (MCP-Anschluss)

KI-Nexus nutzt Werkzeuge fremder Programme über **MCP** (Model Context Protocol). Ein MCP-Server ist ein kleines Programm oder eine Web-Adresse, das Werkzeuge anbietet (z.B. Notizen, Kalender, Datenbank, Git).
Bauplan: [Bauplan-Module.md](Bauplan-Module.md), MCP-Anschluss.

## Einrichten

Einstellungen → **Tools** → „Externe Tools (MCP-Server)“:
1. **Name** (z.B. `notizen`) und **Befehl oder Adresse** eingeben, „Server hinzufügen“. Er wird gleich getestet.
   - Befehl (stdio), z.B. `npx -y @modelcontextprotocol/server-memory` oder `uvx mcp-server-git --repository C:\Projekt`. Läuft über `cmd.exe`, also gehen auch `npx`, `uvx` und `.cmd`.
   - Adresse (Streamable HTTP), z.B. `http://127.0.0.1:8000/mcp`.
2. **Vor jedem Aufruf nachfragen** (Standard an): zeigt Werkzeug und Werte, bevor etwas läuft.
3. **Nur diese Werkzeuge:** durch Komma getrennt, leer = alle.
4. **Testen** startet den Server kurz und zeigt seine Werkzeuge.

Achtung: Ein Befehl läuft mit deinen Rechten. Nur Server einrichten, denen du vertraust.

## Im Chat

Tool **Externe Tools (MCP)** im **+** unter „Recherche“. Es verbindet beim ersten Gebrauch mit allen eingeschalteten Servern und gibt deren Werkzeuge einem Unter-Chat (`server__werkzeug`).
Ist ein Server nicht erreichbar, steht das in der Tool-Karte; die anderen gehen trotzdem. Die Server-Prozesse laufen weiter, bis die App schliesst.

## Wie es funktioniert

- `KiNexus.Core/Mcp/McpClient.cs`: JSON-RPC 2.0. `initialize` → `notifications/initialized` → `tools/list` → `tools/call`. Text-Teile der Antwort werden zusammengefügt, Bilder als „[Bild]“ vermerkt.
- stdio: eine JSON-Nachricht pro Zeile; `ping` des Servers wird beantwortet. HTTP: POST mit `Accept: application/json, text/event-stream`, Sitzung über `Mcp-Session-Id`.
- `McpHub` hält die Verbindungen (60 s Zeit fürs Verbinden), `McpTool` baut die Unter-Werkzeuge.
- Ressourcen, Prompts und Anmeldung (OAuth) kann der Anschluss noch nicht.

Tests: `McpTests` (kleiner Server in PowerShell für stdio, `HttpListener` für HTTP mit JSON und Ereignis-Strom).
