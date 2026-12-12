# Starter corpus and source attribution

The downloader retrieves a selection of 51 U.S. federal banking regulation parts from the eCFR API. XML downloads go into `data/public-corpus/`. Git tracks 12 starter XML files and ignores additional downloads in that directory.

- Source: [Electronic Code of Federal Regulations (eCFR), Title 12—Banks and Banking](https://www.ecfr.gov/current/title-12)
- API: `https://www.ecfr.gov/api/versioner/v1/full/{date}/title-12.xml?part={part}`
- Initial snapshot: 2026-11-19 (latest issue available to the API during download)
- License/status: U.S. federal regulatory text is public-domain U.S. Government work. The eCFR is an editorial compilation; verify current text, source status, and applicability before operational or legal use.
- Coverage: parts 1, 3, 9-16, 21-22, 25, 28, 31-32, 34, 41, 43-45, 47-48, 50-53, 151, 155, 157, 160, 162, 168, 201-202, 204-208, 210-211, 213, 215, 217, 219, 222-223, 225-226, and 228.

This is a U.S.-only demonstration corpus, not a global banking-policy collection. It does not contain institution-specific policies, internal SOPs, customer data, or foreign regulations. eCFR content changes; rerun the downloader with a current date and reindex after verifying each source. The date passed to the versioned API should be an available issue date.

To download the full selection, let the script probe for a recent available issue or pass `-AsOfDate` to reproduce a specific snapshot:

```powershell
.\scripts\download-ecfr-corpus.ps1
```

Then use **Documents → Choose files → Index selected** and select XML files from `data/public-corpus`. The application extracts regulatory sections, stores the indexed passages and SHA-256 source versions in PostgreSQL, and creates embeddings through the configured provider. The embedded index lives in PostgreSQL.

Start with Part 1 for the [demo questions](architecture.md#demo-questions). Add Parts 3 and 9 for the capital and fiduciary scenarios. If an older index shows only generic chunks for a source, reupload its original XML to populate section metadata. **Reindex all sources** works from stored content. An older entry that contains flattened text needs its original XML reuploaded to regain the section structure.
