# 0032 · The portal uses the API

28 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the eighth step of. [How to use it](../../public-api.md).

## What goes through it

- **What somebody does in the portal, a program can do too, with the same call.** The pages send these changes to `/api/v1`: members, invitations and organizations, environments and registries, feeds, base images and projects, automatic builds, maintainers and the stable image, and deployments, rollbacks and removals in Azure. The addresses of the portal's own for these are gone, so nothing works in the portal only.
- **A new feature goes into the API first.** Otherwise the two drift apart again.

## What stays the portal's own

- **What a page shows.** One page needs a mix that no program asks for, such as all applications with their pictures and problems. Those answers follow the page and change with it.
- **Steps on the way to a change**: drafts on the canvas, reviews of a build step by step, and helpers that turn a file into a form. A program sends the complete file or starts a build with one request. Both ways end in the same rules, such as `StoreVersionAsync` for a new version.
- **Frozen parts and local Docker**, as in the [roadmap](../roadmap.md).
- **The e-mail for when an application is down.** Monitoring gets its place in the API with the fifth step of the roadmap.

## A person at the API

- **Somebody who is signed in can use `/api/v1` from the portal's pages.** The request has the cookie, `X-CSRF` with the token of the session, and `X-Organization` with the short name of the organization, because a person can belong to several. A program always uses a key.
- **Permissions count the same for both.** A maintainer of one project gets `projects:maintain` for that project only.
- **`X-CSRF` is needed for reading too.** Another website can't send that header, so it can never use somebody's cookie here.

## Nothing by accident

- **`basedOn` says what you looked at**, wherever two people can change the same thing. When it is something else by now, the answer is `409` with `changed`, or with `newer-version` for a saved file. Without it, yours counts.
- **A check of a deployment has a `plan`.** It is a hash of everything that the check shows. Send it as `basedOn`, and Packboat only deploys when a check would still say the same. The portal first kept the reviewed plan in an encrypted ticket. A hash does the same without a secret, and a program can keep it as long as it likes.
