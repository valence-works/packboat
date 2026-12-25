# Application canvas

**User:** a .NET developer who wants to run a service they built together with the database, broker or other services it needs.

**Journey:** open **Compose application**, add your own service, add what it needs, connect them, and save a version or review the deployment. The first two steps need no image reference, port or digest.

**Layout:** services to add on the left, the canvas in the middle, and an inspector on the right only while something is selected. Below 890 px these stack. Below 530 px the blocks become a list, because there is no room to place them.

## Decisions

- **Services built here come first.** The list shows the newest published image of each service under **Build**, when the workspace may run it.
- **Known values are filled in.** A dropped service gets a free name, its exposed HTTP port and its declared needs. Image, storage, restart policy and user sit under **Advanced**.
- **An open need is offered above the canvas** with one button that adds a fitting service. It disappears once connected.
- **Removing is immediate and can be undone.** This replaces a confirmation. Undo restores the service and its connections, and keeps other edits made since.
- **Positions belong to the canvas, not the version.** They are stored beside the version by service name. Moving a block saves without a new version. Services without a position are placed automatically around the others.

## States

- An empty canvas says how to start. A workspace without published services doesn't show **Built here**.
- If the positions can't be saved, the canvas keeps them and says so.
- Running applications that are being extended keep automatic positions.
- Moving, connecting and adding all work by keyboard: arrow keys on a block, Enter on its handle, Enter in the list.

## Acceptance criteria

- A published service and a database can be added, connected and saved without typing an image reference.
- A block dropped on another one doesn't cover it.
- Positions survive a reload, and moving a block leaves the version number unchanged.
- Someone outside the workspace can't read or change positions.
- The page fits at 320 px.

## Limits

- The canvas doesn't zoom or pan, apart from scrolling.
- Needs come from image descriptions. Packboat doesn't yet read them from NuGet packages, so a service built here has no declared needs until someone describes its image.
- Images published to a cloud registry appear only when an operator has authorized that registry as an image source.
- Reviewing and deploying use the existing screens. They change in the next step.

## Signed-in evidence

`npm --prefix src/Web run test:e2e -- Sqlite --design-only` composes an application this way at 1440 px and 320 px. It uses a pushed image and an inserted publication receipt in place of a real build. The full journey checks the list after a real publication, on SQLite and SQL Server.

![A published service connected to a database](canvas.png)

![The same application at 320 px](canvas-mobile.png)
