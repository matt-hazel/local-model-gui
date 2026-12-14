# LocalChat

A small Windows desktop app for chatting with local models served by [Ollama](https://ollama.com).

- Pick any installed model, streamed replies, Stop button
- Chat history in a sidebar (stored locally in `%LOCALAPPDATA%\LocalChat`)
- Markdown rendering, code blocks with Copy, collapsible "Thinking" for reasoning models
- Settings: Ollama URL, temperature, context length, system prompt
- Tokens/sec shown under each reply

## Run

Start Ollama, then run `publish\LocalChat.exe`. Copy that one file anywhere you like.

Requires the .NET 9 Desktop Runtime and the WebView2 runtime (both already present on this PC; WebView2 ships with Windows 11).

## Build

```powershell
dotnet publish -c Release -o publish
```

For an exe that also runs on PCs without .NET installed (~70 MB larger):

```powershell
dotnet publish -c Release -o publish --self-contained true -p:EnableCompressionInSingleFile=true
```

## Layout

| File | What it does |
|---|---|
| `Program.cs` | The window (WinForms + WebView2) and the bridge to Ollama's HTTP API (`/api/tags`, `/api/chat`) |
| `wwwroot/index.html` | The whole UI (HTML/CSS/JS), embedded into the exe |
| `LocalChat.csproj` | Build settings: single-file exe |

The page never calls Ollama directly; it sends messages to the host, which forwards them, so no `OLLAMA_ORIGINS` / CORS setup is needed.
