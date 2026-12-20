# PhiBridge

A lightweight local OpenAI-compatible HTTP bridge (`http://127.0.0.1:11435/v1`) for Microsoft Windows AI on-device language models (`Microsoft.Windows.AI.Text.LanguageModel` — **Phi Silica** / **Aion Instruct**) built with .NET 10 and Windows App SDK 2.7.

Inspired by [`gnh1201/welsonjs#570`](https://github.com/gnh1201/welsonjs/issues/570).

## Features

- Exposes `GET /v1/models` and `POST /v1/chat/completions` (both non-streaming and SSE `stream: true`) for local clients such as OpenCode / OpenCode2 and Qwen Code.
- Uses a sparse MSIX package identity (`Gracefullight.PhiBridge`) declaring `<systemai:Capability Name="systemAIModels" />` and `<PackageDependency Name="Microsoft.WindowsAppRuntime.2" />`.
- Includes CLI helpers for checking readiness, diagnostics, downloading/provisioning the OS model, and one-shot prompts.

## Prerequisites

- **OS:** Windows 11 24H2/25H2+ (`10.0.26100+`) on a Copilot+ PC (NPU) **or** a supported GPU build (Windows Insider Experimental channel + supported GPU/driver with OS Controlled Feature Rollout enabled).
- **Developer Mode:** Enabled in `Settings > System > For developers` (required for sparse package registration and GPU execution).
- **Runtime:** Windows App Runtime 2.7 (`Microsoft.WindowsAppRuntime.2 >= 2.7.0.0`) and `.NET 10+ SDK` to build.

## Build & Register (Windows PowerShell)

```powershell
# 1. Publish binary
dotnet publish PhiBridge.csproj -c Release -r win-x64 --self-contained true -o "C:\Program Files\PhiBridge"

# 2. Copy package manifest and assets alongside the binary
Copy-Item AppxManifest.xml "C:\Program Files\PhiBridge\AppxManifest.xml" -Force
Copy-Item Assets "C:\Program Files\PhiBridge\Assets" -Recurse -Force

# 3. Register sparse MSIX package identity
Add-AppxPackage -Register "C:\Program Files\PhiBridge\AppxManifest.xml" -ExternalLocation "C:\Program Files\PhiBridge"
```

## Usage

```powershell
# Check package identity and LanguageModel.GetReadyState()
& "C:\Program Files\PhiBridge\PhiBridge.exe" --status

# Full Windows AI readiness diagnostics (LanguageModel, TextRecognizer, ImageDescription, EnsureReadyAsync)
& "C:\Program Files\PhiBridge\PhiBridge.exe" --diag

# Trigger OS model provisioning if ReadyState == NotReady
& "C:\Program Files\PhiBridge\PhiBridge.exe" --prepare

# One-shot inference test
& "C:\Program Files\PhiBridge\PhiBridge.exe" --prompt "Say hello in one sentence."

# Start OpenAI-compatible HTTP server (default port 11435)
& "C:\Program Files\PhiBridge\PhiBridge.exe" --port 11435
```

## Client Example (`opencode.json`)

```json
{
  "provider": {
    "phi-silica": {
      "npm": "@ai-sdk/openai-compatible",
      "options": {
        "baseURL": "http://127.0.0.1:11435/v1",
        "apiKey": "local"
      },
      "models": {
        "phi-silica": {
          "name": "Phi Silica (Windows AI)"
        }
      }
    }
  }
}
```

## License

MIT + NO CLAUDE License (MITNC-1.0) (see [LICENSE](LICENSE)).
