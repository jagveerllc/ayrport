# Security policy

## Reporting a vulnerability

Please **do not** report security vulnerabilities through public issues,
discussions or pull requests.

Report them privately through GitHub:
[Report a vulnerability](https://github.com/jagveerllc/ayrport/security/advisories/new)
(the repository's **Security** tab → **Advisories** → **Report a
vulnerability**).

Please include:

- the affected version (shown by `GET /api/config`) and how Ayrport is deployed,
- a description of the issue and its impact,
- steps to reproduce or a proof of concept,
- any suggested fix.

You can expect an acknowledgement within a few days and an assessment within
two weeks. We'll keep you updated, coordinate a fix and a release, and credit
you in the advisory unless you prefer otherwise. Please give us a reasonable
time to release a fix before disclosing the issue publicly.

## Supported versions

Security fixes are made in the latest release. Older versions aren't patched;
upgrade to the latest release to get fixes.

## Scope and hardening notes

In scope: the backend API and processing worker, the package processor, the
web app, the game SDK and bridge, the container images, the Helm chart and the
compose files in this repository. Games published on an Ayrport are their
publishers' code and out of scope, but a game escaping its isolation (reaching
the app's API with a person's credentials, another game's data, or the
processor's host) is very much in scope.

Deployment choices that matter for security:

- Serve games from a domain of their own (`GameDelivery:RootDomain`), never
  the app's host or a parent of it, and never set an authentication cookie for
  a domain shared with game origins.
- Run processor Jobs in a namespace of their own with the chart's
  ResourceQuota and NetworkPolicy, and pin the processor image by digest. The
  Jobs must get no Kubernetes token, Secret or cloud identity.
- Keep the upload and release buckets private. The API streams game files to
  players after checking access. Each processor Job gets short-lived signed
  URLs to read its own input and write its own output.
- Keep secrets (database password, Accounts client secret) in a Secret
  or `.env` file, never in values files or images.
- The Helm chart runs every container as non-root with a read-only root
  filesystem and NetworkPolicies on by default.
