# Deploy and Operate

Deploying has since moved [into the designer](../deploy-in-the-designer/README.md). What this page says about the Deploy view describes how it was before.

**User:** a developer who has designed an application and wants it running, and later wants to know whether it still is.

**Journey:** open the application, choose **Deploy…**, answer where it should run, supply what is missing, review and deploy. The running copy then opens on the same canvas, with its place, health and address beside it.

**Layout:** Applications shows one list with every application, its latest version and where it runs. Inside an application, **Design**, **Deploy** and **Operate** are three views of the same thing. Deploy asks the question on the left and shows what will be created on the right. Operate shows the canvas on the left and the details on the right. Both stack on narrow screens.

This replaces the three task pages described in [Applications by task](../application-composer/tasks.md). They made people choose a task before they chose an application.

## Decisions

- **One button deploys.** **Deploy…** saves the design first when it changed, so a deployment always comes from a known version.
- **Where comes before what.** Docker, a named environment, Kubernetes and an Azure environment are one list of places. Changing the place clears secrets, storage and server choices.
- **Azure keeps its own review.** Continue opens it with the version and environment filled in. Progress, updates and rollback stay on that page. The list and Operate show what runs in Azure and link to it.
- **Reviewing stays a separate step.** Nothing starts until **Deploy application**.
- **Environment values** is a link beside the three views, because it belongs to the application and not to one version or one deployment.
- **Less common ways to start** stay as links below the list: templates, a single image, imported requirements, examples.

## States

- A saved application that runs nowhere shows **Not running**. It shows **Status unknown** when a place it could run in didn't answer. The list and designs stay usable, but deploying waits for the runner.
- Without a local runner, Deploy offers the Azure environments and links to the web server when there is one. With neither, it explains what is missing.
- Viewers can open running applications but don't see designs or deployment controls. They also see what runs in Azure.
- Design and Deploy share one draft. Deploy asks to save changes first. Following a link or the menu asks before dropping them.
- Several running copies of one application get links to each other.
- Old Design, Deploy and Operate bookmarks open the list.

## Acceptance criteria

- An unsaved design can be deployed without choosing **Save version** first.
- The review names the exact version, place, images and connections.
- A running application links to the version it came from and to the other versions.
- The pages work by keyboard and fit at 320 px.

## Limits

- Deploying another version creates a second copy beside the running one. Only Azure replaces a running version in place.
- A single image, templates and extending a running application skip the version and go straight to the review.
- The browser's Back button and closing the tab drop an unsaved design without asking.
- Linux web servers keep their own page.

## Signed-in evidence

The Applications journeys in [README](../../../README.md#exercise-the-first-slice) cover these screens on SQLite with Docker. The Kubernetes journeys and the requirements import were updated to match but not run.

These screenshots predate the **Environment values** link in the header.

![Choosing where an application runs](deploy.png)

![A running application](operate.png)

![The same application at 320 px](operate-mobile.png)
