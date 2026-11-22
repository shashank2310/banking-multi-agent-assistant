# Security policy

## Scope

This public repository is a reference implementation. Do not submit confidential information, bank documents, customer/employee data, credentials, tenant identifiers, or internal infrastructure details in issues, pull requests, or discussions.

## Reporting a vulnerability

Do not report exploitable vulnerabilities in a public issue. Use GitHub's private vulnerability reporting feature for this repository if it is enabled. Otherwise, contact the repository maintainer using a private channel published by the repository owner. Include a concise impact description and safe reproduction details, but no real banking data or secrets.

Please allow the maintainer a reasonable opportunity to investigate and coordinate a fix before public disclosure. Do not test this sample against systems you do not own or have explicit permission to assess.

## Supported versions

Only the latest version on the default branch is currently supported. This policy may change as releases are published.

## Deployment warning

The sample has not been independently security-certified or approved for regulated/bank production use. Review and test authentication, authorization, tenant/document isolation, data retention, model safety, dependencies, and deployment settings before use. See [deployment guide](docs/deployment-guide.md).
