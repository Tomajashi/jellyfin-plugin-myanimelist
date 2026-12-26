# Jellyfin MyAnimeList Plugin

An open-source **Jellyfin 12.4+** plugin that connects to the official [MyAnimeList API v2](https://myanimelist.net/apiconfig/references/api/v2) so Jellyfin users can browse their MAL anime list, hide anime already present in their Jellyfin library, request missing anime, and sync scores two-way with [K3ntas/jellyfin-plugin-ratings](https://github.com/K3ntas/jellyfin-plugin-ratings).

## Features

- **Official MyAnimeList API v2 Integration**
  - Pull any user's public anime list with your MAL Client ID (`X-MAL-CLIENT-ID`).
  - Full **OAuth 2.0 PKCE** (`plain` challenge, as required by MAL API v2) for private anime lists and pushing score updates back to MyAnimeList, with automatic token refresh.
  - Paginated fetching (`paging.next`), rate-limit retries, and configurable per-user caching.
- **Jellyfin Library Matcher & Hide-in-Library Filter**
  - Matches MAL anime against your Jellyfin `Series` and `Movie` items via Provider IDs (`Mal`, `MyAnimeList`), normalized canonical/English/Japanese/synonym titles (with season-suffix handling), and Levenshtein fuzzy similarity scoring.
  - One-click **Hide anime already in library** toggle, status filters (`watching`, `plan_to_watch`, `completed`, `on_hold`, `dropped`), live title search, sorting, and direct **Open in Jellyfin** links.
- **Request Missing Anime**
  - **Built-in Jellyfin Request Queue** (`DataPath/myanimelist/requests.json`) with duplicate prevention, admin Approve/Decline/Available controls, and automatic transition to `Available` once a requested anime appears in the library.
  - **Optional Jellyseerr / Overseerr / Seerr Integration** that resolves TMDB IDs automatically and submits TV/movie requests.
- **Two-Way Score Sync with `K3ntas/jellyfin-plugin-ratings`**
  - Configurable direction (`Bidirectional`, `MalToJellyfin`, `JellyfinToMal`) and conflict resolution (`PreferNewest`, `PreferMal`, `PreferJellyfin`).
  - Zero hard DLL dependency: connects live to `RatingsRepository` via DI when `jellyfin-plugin-ratings` is installed, falls back to atomic read/write on `DataPath/ratings/ratings.json` (preserving existing reviews), and optionally mirrors Jellyfin's native `UserData.Rating`.
  - Includes a **Dry-Run Preview** in the UI and a Jellyfin **Scheduled Task** (`Sync MyAnimeList & Ratings Scores`).

## Installation

1. In Jellyfin, open **Dashboard → Plugins → Repositories → +**.
2. Add the repository manifest URL:
   ```text
   https://raw.githubusercontent.com/Tomajashi/jellyfin-plugin-myanimelist/main/manifest.json
   ```
3. Install **MyAnimeList** from the catalog and restart Jellyfin.

> **Tip:** To publish a release package and populate `manifest.json`, push a git tag such as `v1.0.0.0` (or run the **Release Plugin** GitHub Actions workflow manually).

## Setup Guide

1. Go to <https://myanimelist.net/apiconfig> and create a free API client.
   - Copy the **Client ID** into **Dashboard → Plugins → MyAnimeList → Plugin Settings**.
   - *(Optional, for private lists and pushing scores to MAL)* Add your Jellyfin OAuth callback URL as an App Redirect URL in MAL:
     ```text
     https://<your-jellyfin-host>/MyAnimeList/Auth/Callback
     ```
2. *(Optional)* Enable **Jellyseerr / Overseerr** in Plugin Settings, enter your server URL & API key, and click **Test Jellyseerr Connection**.
3. *(Optional)* Configure **Score Sync** direction and conflict resolution. If `K3ntas/jellyfin-plugin-ratings` is installed, it is detected automatically.
4. Open **MyAnimeList** from the Jellyfin menu (or Plugin Settings → **Browse MAL List**) to link your MAL account!

## REST API Endpoints

| Method | Route | Description |
| :--- | :--- | :--- |
| `GET` | `/MyAnimeList/Account` | Get linked MAL account status for the current user |
| `POST` | `/MyAnimeList/Account/Link` | Link a public MAL username |
| `POST` | `/MyAnimeList/Auth/Start` | Start OAuth 2.0 PKCE flow |
| `GET` | `/MyAnimeList/Auth/Callback` | OAuth 2.0 redirect callback |
| `DELETE` | `/MyAnimeList/Account` | Unlink MAL account |
| `GET` | `/MyAnimeList/List` | Fetch MAL list matched against library (`hideInLibrary`, `status`, `search`, `sort`, `refresh`) |
| `GET` | `/MyAnimeList/Requests` | View built-in anime request queue |
| `POST` | `/MyAnimeList/Requests` | Create anime request (built-in + optional Jellyseerr) |
| `PUT` | `/MyAnimeList/Requests/{id}/Status` | Update request status (Admin) |
| `DELETE` | `/MyAnimeList/Requests/{id}` | Cancel/delete request |
| `POST` | `/MyAnimeList/Jellyseerr/Test` | Test Jellyseerr/Overseerr connectivity (Admin) |
| `GET` | `/MyAnimeList/Sync/Status` | Check Ratings plugin detection & score sync mode |
| `POST` | `/MyAnimeList/Sync/Scores` | Run dry-run preview or live two-way score sync |

## Building & Testing from Source

Requires **.NET 10.0 SDK**:

```bash
dotnet restore Jellyfin.Plugin.MyAnimeList.sln
dotnet build Jellyfin.Plugin.MyAnimeList.sln -c Release --no-restore
dotnet test Jellyfin.Plugin.MyAnimeList.sln -c Release --no-build
```

## License

Licensed under the [MIT License](LICENSE). Anyone is free to use, modify, distribute, and adapt this project.
