# 🎬 ShowStasher

## 📄 Description

A desktop WPF application that helps you organize, rename, and categorize your collection of movies, TV shows, and anime. ShowStasher fetches metadata from TMDb and Jikan, renames files accordingly, groups them into folders, and caches metadata locally for offline access.

Whether you're tidying up a messy media folder or maintaining a pristine archive, ShowStasher's automation has your back.

## ✨ Key Features

-	🧠 Smart Filename Parsing – Automatically detects titles, seasons, and episodes from filenames
-	🌐 Metadata Fetching – Uses TMDb for general content and Jikan for anime
- 	🗂 Folder Organization – Sorts content into structured folders by title and season
-	💾 Offline Support – Caches metadata in SQLite for speed and reliability
-	🪪 API Key Prompt – Handy dialog to securely enter and store your TMDb key
-	🧪 Dry Run Preview – Visualize the folder layout before making any file changes
-	🕘 History Viewer – Browse and delete logs of moved files
-	🎨 Polished UI – Metro-styled interface built with MahApps.Metro

## 📺 ShowStasher.Viewer (Netflix-style library browser)

A companion WPF app in this solution (`ShowStasher.Viewer/`) for browsing the organised
library — by default `E:\Movies` and `E:\TV Series` on the drive labelled **“Mr Legend”**
(configurable in Settings). It reuses ShowStasher's filename parser, TMDb HTTP/throttle
code and the shared `%APPDATA%\ShowStasher\Database.db` cache (including your TMDb key).

- Netflix-style streaming cards in ShowStasher's own dark-mode design: hero banner,
  poster rails (Trending, Recommended, “Because you like…”, Top rated, Recently
  added, Continue watching) and a filterable Movies / TV Series card grid (genre —
  with TMDb’s Fantasy/Sci-Fi-&-Fantasy split aliased — plus minimum rating, decade,
  original language, Anime-only, and sort by title/year/rating/popularity/recent)
- Detail page per title: backdrop, synopsis, genres, rating, cast, embedded YouTube
  trailer (opens in your default browser), season/episode list with TMDb episode titles, “More like this”
- Play opens the file in your default player (e.g. VLC); the Viewer never moves files
- **Watch Later** — tap “＋ Watch Later” on any title's detail page (library or
  trending-not-owned) to save it; find everything under the Watch Later tab or the
  Home rail, and remove items with the ✕ on their card
- **Manual watched marking** — “Mark watched” on a title's detail page (movies
  toggle the film; series mark/unmark all episodes, with per-episode toggles in
  the episode list). Watched titles get a ✓ badge, appear under “Finished
  watching”, honour the Hide-watched filter, and leave Watch Later
- **Rescan & re-match** — the header ⟳ Rescan button re-scans the library folders
  anytime, and a matched title's detail page always offers “Change match…” to
  correct its TMDb match
- **4K badges** on cards whose files are 2160p/UHD, resolution in the meta line,
  and poster sizes that scale up with your window/TV
- **Recommendations check the drive first** — “Recommended for you” / “More like this”
  are intersected with your scanned library, so only owned titles are suggested.
  Trending is split into an owned rail plus a separate **“Trending — not in your
  library”** rail whose cards open a trailer/details page (no playback) for titles
  you don't own yet
- First run matches artwork/metadata from TMDb in the background (progress in the
  status bar); unmatched titles can be fixed manually via “Find match…”

Run it with:

```powershell
dotnet run --project ShowStasher.Viewer/ShowStasher.Viewer.csproj
```

See [`SCHEMA.md`](SCHEMA.md) for architecture, database schema and handover notes.

## 🛠️ Technologies Used
-	C# (.NET 8)
-	WPF (MVVM Pattern)
-	CommunityToolkit.Mvvm
-	SQLite
-	MahApps.Metro
-	TMDb API
-	Jikan API


## 📦 Installation
1. 	Clone the repository:
```bash
git clone https://github.com/ThePrince05/ShowStasher.git
```

2.	Open the project in Visual Studio 2022 or newer.
3. 	Build and run the app (F5) or publish it for distribution.
4.	On first run, enter your TMDb API Key when prompted.

✅ .NET Target: net8.0-windows  
✅ Minimum OS: Windows 10+ (x86)		
## 📥 Input Folder Guidelines
To ensure ShowStasher works correctly, follow these guidelines when choosing a source folder:
- ✅ Put only media files directly inside the folder you select.
- 🚫 Do not include subfolders — nested folders will be ignored.
- 📄 Supported input file types include most video formats.

## 📌 Example Input Folder:  
```
📁 Unsorted  
├── Naruto S05E99.mkv  
├── Inception 2010.mkv  
├── 1917.2019.mp4  
├── Breaking Bad S01E01.mkv  
```



## 🗂️ Folder Structure Output
ShowStasher organizes your files into a clean and consistent layout for TV shows, anime, and movies, sorted alphabetically — including titles starting with numbers.

```
📁 TV Series
├── 📁 B
│   └── 📁 Breaking Bad
│       └── 📁 Season 1
│           ├── 01 - Pilot.mkv
│           └── 02 - Cat's in the Bag....mkv
│
├── 📁 N
│   └── 📁 Naruto
│       └── 📁 Season 5
│           └── 099 - The Will of Fire Still Burns.mkv
│
├── 📁 1 - 1000
│   └── 📁 13 Reasons Why
│       └── 📁 Season 1
│           └── 01 - Tape 1, Side A.mkv

📁 Movies
├── 📁 I
│   └── 📁 Inception
│       └── 🎬 Inception (2010).mkv
│
├── 📁 S
│   └── 📁 Spider-Man Across the Spider-Verse
│       └── 🎬 Spider-Man Across the Spider-Verse (2023).mp4
│
├── 📁 1 - 1000
│   └── 📁 1917
│       └── 🎬 1917 (2019).mkv
```




## 🧪 Usage
Watch a quick demo of the app in action:  
📺 [YouTube Demo](https://youtu.be/NoxNuSmkIPo)

The video covers:
- Setting up API keys
- Organizing a sample folder with movies and anime
- Using the dry-run preview
- Viewing and managing move history

⚠️ Note:

- "For series or anime, make sure filenames include tags like S01E01 so the app can detect season and episode numbers."

- "If a file isn’t picked up properly, try renaming it to a cleaner format - just the title or title with S01E01 works best."

- 🌀 Anime files are also moved to the  TV Series folder, and handled just like other TV series.

## 🤝Contributing and Contacts
I welcome contributions, suggestions, or questions!
Feel free to reach out via email: princesithole49@gmail.com

## 📝 License
This project is licensed under the **[Apache License 2.0](LICENSE)**.
