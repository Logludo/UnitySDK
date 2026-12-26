# LogLudo Unity SDK

Zero-dependency, privacy-first game analytics, 2D/3D SceneLytics™ spatial heatmaps, progression funnels, in-memory aggregators, crash recovery, and A/B experiments for **Unity 2021.3 LTS+** and **Unity 6** (Mono, IL2CPP, Desktop, WebGL, Android, iOS).

## Installation

### Option 1: Automatic GitHub Integration (Recommended)
Connect your repository on **LogLudo Dashboard → Integration**. Autolytics injects the embedded UPM package at `Packages/com.logludo.sdk/`, embeds your verified Game ID, and instruments your C# gameplay scripts automatically.

### Option 2: Embedded UPM Package (Manual)
1. Copy `Packages/com.logludo.sdk/` into your Unity project's `Packages/` folder.
2. Open **Window → LogLudo → Settings** (or **Edit → Project Settings → LogLudo Analytics**) and enter your **Game ID** (saved to `Assets/Resources/LogLudoSettings.asset`), or call `LogLudoSDK.Configure(new LogLudoOptions { GameId = "YOUR_GAME_ID" });` at startup.

### Option 3: Unity Package Manager (Git URL)
In **Window → Package Manager → + → Add package from git URL…**, enter:
```
https://github.com/LogLudo/UnitySDK.git?path=/Packages/com.logludo.sdk
```

## Quick Start

```csharp
using System.Collections.Generic;
using LogLudo;
using UnityEngine;

public class PlayerController : MonoBehaviour
{
    void Start()
    {
        // Track 2D or 3D player trajectory automatically (call once at spawn)
        LogLudoSDK.TrackPath(transform, 60);
    }

    public void OnPlayerDeath(string cause)
    {
        LogLudoSDK.SendEvent("gameplay", new Dictionary<string, object>
        {
            { "action", "player_death" },
            { "cause", cause },
            { "track_id", transform }
        });
    }
}
```

`session_start`, `session_end`, active `SceneManager` transitions (`scene_exit`), 10-second `performance` FPS pings, offline persistence, and unhandled exception/crash recovery all run automatically via `[RuntimeInitializeOnLoadMethod]`.

## SceneLytics™ Capture Hotkeys (Play Mode / Dev Builds)

- **Ctrl + Shift + F9**: Capture current 2D or 3D scene and upload tiles + manifest to SceneLytics™.
- **Ctrl + Shift + F10**: Walk all scenes in `EditorBuildSettings` / Build Settings and capture them automatically.
- **Window → LogLudo → SceneLytics 3D**: Overlay recorded 3D `Track3D(...)` points and sightlines inside the Unity Scene View.

## Key Features

- **Funnels & A/B Experiments**: `LogLudoSDK.FunnelStep()`, `FunnelDropoff()`, `Experiment()`, and `WhenExperimentsReady()`.
- **In-Memory Aggregators**: `LogLudoSDK.AggregateAdd()` / `AggregatePop()` / `AggregateGetAll()` for high-frequency `Update()` counters.
- **Scenelytics™ 2D, 3D & UI**: `TrackPath()`, `StartLink()` / `GetLink()` / `ClearLink()`, `Track3D()`, `LogLudoUITracker` component, `TrackUI()`, `TrackUIImpression()`, and `TrackUIMiss()`.
- **PlayLytics™ Playtest Exports**: Set `playtestMode = true` in `LogLudoSettings.asset` (or `LogLudoOptions.PlaytestMode = true`) to auto-mount the `F8` in-game feedback overlay. Manual helpers: `EnablePlaylytics()`, `OpenPlaylyticsFeedback()`, `FinishPlaytest()`.
- **Dynamic Sampling**: Syncs `sample_rate` from `/v0/config` into `logludo_config.json` (keeping `error` and `monetization` at `100%`).

## Running Unit Tests

```bash
dotnet test Tests~/LogLudo.Tests/LogLudo.Tests.csproj
```
