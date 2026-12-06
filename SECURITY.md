# Security

## Reporting a problem

Please don't open a public issue for a security problem. Use GitHub's private reporting instead: **Security → Report a vulnerability** on this repository. You'll get a reply as soon as possible.

## How updates are protected

- Updates come only from this repository's GitHub Releases, over HTTPS.
- Each downloaded package is checked against the SHA-256 checksum published with the release before it can be installed. A package that doesn't match is thrown away.
- An update is only installed when you restart or close Trimbox, never while you are saving.

## Supported versions

Only the newest release gets fixes.
