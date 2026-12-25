# Shorter menu

> Replaced by [one menu on the left](../vertical-menu/README.md).

**User:** a .NET developer who makes services from NuGet packages and runs them in applications.

**Journey:** open Packboat, find the area for the task, and reach any page in at most two choices.

| Area | Pages |
|---|---|
| Build | Services you make from packages. Each has its build plan, packages, builds, candidates, build and publish, and releases. |
| Applications | Applications, Deployments, Templates (was Marketplace) |
| Environments | Environments, Databases (was Resources), Web server where enabled, Business map |
| Settings | Package feeds, Base images, Container registries, People and access (was Organization access) |

**Layout:** the header holds the four areas at every width. The current area lists its pages in one row, or in a side list under Settings. The side menu is gone, which leaves its width to the page. A breadcrumb appears only inside a service and on pages the area doesn't list.

**States:** members who can't manage access don't see People and access. Web server appears only where the operator enabled it. An account without an organization keeps the setup and invitation screens.

## Acceptance criteria

- Existing addresses, bookmarks and browser history keep working.
- Moving between a recorded run and its map keeps the selected run and resource.
- The header, page rows and content work by keyboard and fit at 320 px.
- Moving to another area puts focus on the new page's content.

## Limits

- The API, database and code still say *project* for a service you build.
- The business map and its configuration still say *image project*, because *service* already means the logical service there.
- The composer, Deploy and Operate screens are unchanged.

## Signed-in evidence

`npm --prefix src/Web run test:e2e -- Sqlite --workspace-navigation` signs in, visits every area at 1440 px and 320 px by keyboard, and follows old bookmarks.

![Environments at 1440 px](environments-desktop.png)

![Settings at 320 px](settings-mobile.png)
