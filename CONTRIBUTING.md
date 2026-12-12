# Contributing

Thanks for helping improve this public reference project.

## Before opening a change

- Do not submit credentials, real bank documents, customer/employee data, production tenant identifiers, internal URLs, or other confidential information.
- Keep changes focused and explain security, privacy, authorization, and data-retention impacts.
- Include or update tests for behavior changes. Update README or the relevant architecture/deployment documents when contracts or configuration change.
- Use synthetic or public test fixtures only.

## Validate locally

```powershell
npm ci
npm run build
dotnet restore Banking-Multi-Agent-Assistant.slnx
dotnet build Banking-Multi-Agent-Assistant.slnx --configuration Release --no-restore
dotnet test Banking-Multi-Agent-Assistant.slnx --configuration Release --no-build
```

Azure-backed behavior requires separately configured Azure services and Entra identity; do not put credentials in the change. Review the [security policy](SECURITY.md) and [deployment guide](docs/deployment-guide.md) before proposing infrastructure or identity changes.

By contributing, you agree that your contribution may be distributed under the license, if any, selected by the repository owner. This repository currently contains no license grant; clarify licensing with the maintainer before relying on contribution terms.
