# Code signing policy

TarazedCad's Windows releases are signed through the free open-source programme of SignPath Foundation, once the
project's application is approved. Until then the Windows download is not signed, and Windows may warn before
it opens it.

When a release is signed, it carries this line: Free code signing provided by [SignPath.io](https://signpath.io),
certificate by [SignPath Foundation](https://signpath.org).

## What is signed

Only the Windows package attached to a release on this repository's
[Releases page](https://github.com/KyBamboo/TarazedCad/releases): `TarazedCad-<version>-win-x64.zip`. Inside it,
TarazedCad's own files are signed: `TarazedCad.exe`, the `TarazedCad.*.dll` files and the add-ons in `addons/`
(`.signpath/artifact-configuration.xml` lists them). The .NET runtime files beside them are Microsoft's and keep
Microsoft's own signatures.

## How a release is built and signed

1. A release is published on GitHub with a version tag (such as `v187`).
2. The [Release workflow](.github/workflows/release.yml) builds the program from that tag's source on a
   GitHub-hosted machine, checks that the packaged program runs, and keeps the unsigned package with the run.
3. The workflow sends that package to SignPath. Nothing is signed without an approver approving the request by
   hand on SignPath's site.
4. The signed package comes back to the same workflow, which attaches it to the release.

The signing key is held by SignPath. It is never in this repository, in GitHub, or on anyone's computer.

## Team roles

| Role | Who | What they do |
| --- | --- | --- |
| Committers and reviewers | [Kyle Tucker](https://github.com/KyBamboo) | Write and change the source, and review every change from anyone else before it is merged |
| Approvers | [Kyle Tucker](https://github.com/KyBamboo) | Approve each signing request on SignPath |

Everyone in these roles signs in to GitHub and to SignPath with two-factor authentication.

## Privacy

TarazedCad sends nothing over the network. It has no account, no telemetry and no update check, and your designs
stay where you save them. It opens a web page in your browser only when you click a link in it (such as the
source code or "Buy me a coffee"), and then it is your browser that goes there.

The version in a web page, [tarazedcad.com](https://tarazedcad.com/), runs inside your browser in the same way: the
page and the program come from the site, and your designs stay on your computer. The site sets no cookies and
loads nothing from other sites.

## Reports

A file signed for this project that you think is not from this repository, or that does something this page does
not say: write to [Tucker.Kyle@Live.com](mailto:Tucker.Kyle@Live.com) or open an issue here.
