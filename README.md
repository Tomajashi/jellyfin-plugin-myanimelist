# Jellyfin MyAnimeList Plugin

An open-source Jellyfin 12.4+ plugin that integrates with the official [MyAnimeList API v2](https://myanimelist.net/apiconfig/references/api/v2) so Jellyfin users can browse their MAL anime list, hide shows/movies already in the Jellyfin library, request missing titles, and optionally sync scores with [K3ntas/jellyfin-plugin-ratings](https://github.com/K3ntas/jellyfin-plugin-ratings).

## Features

- **Official MyAnimeList API v2 Integration**
  - Pull any user's public anime list using your MAL Client ID (`X-MAL-CLIENT-ID`), or link accounts with **OAuth 2.0 PKCE** for private lists and writing score updates back to MAL.
  - Automatic pagination, token refresh, and per-user caching.
- **Jellyfin Library Matcher & Hide-in-Library Filter**
  - Matches MAL entries against your Jellyfin `Series` and `Movie` libraries using provider IDs (`Mal`, `AniDb`, `AniList`, `Tmdb`, `Tvdb`) plus normalized multi-title matching (canonical, English, Japanese, and synonyms).
  - One-click **Hide anime already in library** toggle, status filters (`watching`, `completed`, `plan_to_watch`, `on_hold`, `dropped`), and direct links to matched library items.
- **Request Missing Anime**
  - Built-in request queue stored inside Jellyfin with admin approval/status management.
  - Optional **Jellyseerr / Overseerr / Seerr** integration to automatically resolve TMDB IDs and submit TV/movie requests.
- **Two-Way Score Sync with `jellyfin-plugin-ratings`**
  - Configurable direction (`Bidirectional`, `MalToJellyfin`, `JellyfinToMal`) and conflict resolution (`PreferNewest`, `PreferMal`, `PreferJellyfin`).
  - Integrates directly with `K3ntas/jellyfin-plugin-ratings` (`RatingsRepository` / `ratings.json`) and mirrors Jellyfin's native `UserData.Rating`.
  - Includes a dry-run preview and a Jellyfin Scheduled Task for automatic syncing.

## Requirements

- **Jellyfin Server**: `12.4.0` or newer (`.NET 10.0`)
- **MyAnimeList API Client ID**: Create a free API client at <https://myanimelist.net/apiconfig>
  - For read-only public lists: only the **Client ID** is required.
  - For private lists and pushing scores to MAL: configure an OAuth 2.0 redirect URI pointing to your Jellyfin server's callback endpoint (`/MyAnimeList/Auth/Callback`).

## Installation

Add this repository URL in Jellyfin (**Dashboard → Plugins → Repositories → +**):

```text
https://raw.githubusercontent.com/Tomajashi/jellyfin-plugin-myanimelist/main/manifest.json
```

Then install **MyAnimeList** from the plugin catalog and restart Jellyfin.

## Building from Source

Requires the **.NET 10.0 SDK**:

```bash
dotnet build -c Release
dotnet test
```

## License

Licensed under the [MIT License](LICENSE). Anyone is free to use, modify, and adapt this project.
