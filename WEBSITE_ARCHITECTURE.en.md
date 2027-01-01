# Website and publishing boundaries

[中文](WEBSITE_ARCHITECTURE.md) · [日本語](WEBSITE_ARCHITECTURE.ja.md)

Check out RelaxKonOS and RelaxKonPlatform side by side. Each has its own Git repository and solution. OS owns the hosts, SDK, official apps and modules. Platform references shared OS projects and treats source files as read-only during packaging. Paths below start at the platform root.

| Directory | Responsibility |
| --- | --- |
| [Frontend/website](Frontend/website/README.en.md) | Public site, routing, localization and Markdown rendering |
| [Backend/RelaxKonServer](Backend/README.en.md) | Website and store APIs, documents, release notes and download manifests from Content |
| [Frontend/admin](Frontend/admin/README.md) | Local submissions, reviews, channel selection and task progress |
| [Backend/RelaxKonPublisherServer](Backend/RelaxKonPublisherServer/README.md) | Loopback management API, authorization, jobs and logs |
| [Backend/RelaxKonBuild](Backend/RelaxKonBuild/README.md) | Build, verify, sign and publish apps and modules |

## Public site

The website uses a typed client with relative `/api` URLs. Edit all three languages under `Backend/RelaxKonServer/Content/Docs`. The browser retrieves documents through the API. Downloads use controlled endpoints. Neither backend serves Angular or Razor pages.

## Local publishing

The admin and website builds go to `dist/admin/browser` and `dist/website/browser` respectively. Keep the admin UI and management API local and out of public deployments. The browser may submit only approved parameters. Never pass arbitrary commands or signing keys.

The backend stages and verifies artifacts in a separate workspace before authorized channel publication. Never overwrite website Content directly. Keep credentials, local settings and source snapshots off the public site. Exclude credentials and private settings from Git.

[Setup and verification](README.md) · Update the Chinese, English and Japanese editions together.
