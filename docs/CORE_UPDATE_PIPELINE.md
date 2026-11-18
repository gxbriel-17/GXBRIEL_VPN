# Core Safe Update Pipeline

## 1. Safe Update Pipeline Overview
Updates to external network cores follow a 5-step strict staging and verification sequence:

```mermaid
sequenceDiagram
    participant UI as Core Package UI / Auto
    participant CPM as CorePackageManager
    participant GHR as GitHubReleaseProvider
    participant CAR as CoreAssetResolver
    participant SAE as SafeArchiveExtractor
    participant FS as Local Filesystem & SQLite

    UI->>CPM: InstallOrUpdateAsync(coreId)
    CPM->>GHR: GetLatestReleaseAsync(def)
    GHR-->>CPM: CoreReleaseInfo (ETag / Cached)
    CPM->>CAR: ResolveAsset(def, release, Win, Arch)
    CAR-->>CPM: CoreReleaseAsset
    CPM->>CPM: Download to Temp & Verify SHA256
    CPM->>SAE: ExtractArchiveSafely(tempZip, stagingDir)
    SAE-->>CPM: Extracted to staging/
    CPM->>CPM: ValidateCandidateAsync (version check & self-test)
    alt Validation Succeeded
        CPM->>FS: Copy staging to versions/newVersion/
        CPM->>FS: Current -> KnownGood, Candidate -> Current
        CPM->>FS: Update current.json & CorePackage table
        CPM-->>UI: Success (State: Current)
    else Validation Failed
        CPM->>FS: Delete staging, State: Broken
        CPM-->>UI: Failure
    end
```

## 2. Release Provider Caching & Rate-Limit Resilience
`GitHubReleaseProvider` includes:
- **ETag Caching**: Sends `If-None-Match: <etag>`, handling HTTP 304 Not Modified without consuming API rate limits.
- **Rate-Limit Fallback**: On HTTP 403 or 429 rate limit errors, returns cached release metadata.
- **Asset Filtering**: Ignores checksum text files (`.sha256`), signatures (`.asc`), and source archives (`Source code.zip`).

## 3. Platform & Architecture Matching
`CoreAssetResolver` matches assets according to:
- Operating System: `windows`, `win`
- Architecture: `amd64`, `x86_64`, `x64` for 64-bit Intel/AMD; `arm64`, `aarch64` for 64-bit ARM.
- Archive formats: `.zip`, `.tar.gz`, `.exe`.
