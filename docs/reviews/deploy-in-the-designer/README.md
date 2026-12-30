# Deploy in the designer

30 December 2026. The owner approved this from a [mockup](https://claude.ai/artifact/LYVzaYvC7jducAoYqYfA18) that shows the whole design. It is built in four steps: the deploy panel, progress on the blocks, live output per service, and a new details panel in Operate. This page describes the first two steps.

**User:** a developer who changed a design and wants it running, without losing sight of what they changed.

**Before:** **Deploy…** saved a version and opened another page. Azure had a second form after that, where people chose the version and the environment again. Cancel went to the list of applications.

**Journey:** choose **Deploy…** in the design. A panel opens at the right, beside the canvas. It names the place, shows what changes for each service, and asks only for what is missing. **Deploy to Production** starts it. The panel then shows how it goes, and every block says which step it is in and for how long. Cancel, the cross, Escape and the browser's Back button all return to the same design.

## Decisions

- **A panel and not a dialog.** A dialog covers the blocks that the review is about. The palette and the details make room, and the canvas can't be edited while the panel is open.
- **Opening the panel saves nothing.** With unsaved changes, the button says **Save version 2 and review**, so a version only appears when somebody continues.
- **The place is filled in** when a link names it, when the application already runs in Azure, or when there is only one. **Change** shows the others. Otherwise the panel asks.
- **Azure needs no form of its own.** The check starts as soon as the place is known. Another place or public address checks again.
- **Blocks take part in the review.** For Azure, each block says whether it is new, changes or stays the same. Choosing a block scrolls the panel to that service.
- **There is no Deploy tab.** Deploying is something people do in the design. Links to deploy a version still work: they open the design with the panel.
- **Typed secrets stay** while somebody looks at the design or another Azure environment, and leaving asks first. They aren't stored.

## While it deploys

- **People stay in the design.** Before, Operate opened after the last button. Now the panel shows three phases, Start, Check and Switch over, a running clock and how long the last deployment took.
- **Every block has its own state:** a dot, a word, the time that this step takes, and a bar that moves only while something happens. A block that waits stands still.
- **No percentage and no time left.** Azure gives neither, so Packboat doesn't make one up.
- **Keep designing** closes the panel and changes nothing about the deployment. A button above the design says how it goes and opens the panel again. Each environment has its own, so one deployment never hides how another ended. It also shows what somebody else started: a deployment, a rollback or a removal.
- **It worked:** **Open app** and **See how it runs**. The panel stays until somebody closes it.
- **It failed:** the block and the panel name the service and the reason. **Fix web** opens that service in the design, and **Try again** goes back to the review. For another version than the open one, and for a rollback or a removal, the panel points to Operate instead. Packboat only says that the old version serves a service after it checked that.
- **Operate shows the same** when somebody opens it during a deployment, a rollback or a removal.
- **When Packboat can't read how it goes,** the clocks stop and the panel says that the status is unknown.
- **The clock follows the server,** so a computer with a wrong time still shows the right duration. A screen reader hears the steps and not every second.

## States

- **Unsaved changes:** what continuing saves, and as which version.
- **The design isn't ready:** the message appears in the design, where it can be solved, and the panel stays closed.
- **Azure is still being read, or the check fails:** a message, and **Check again**.
- **The environment in a link is gone:** the panel says so and nothing is chosen. When the last environment disappears while the panel is open, the draft stays.
- **The file view is open:** Packboat reads the file first, so the canvas beside the panel shows it. A mistake in the file keeps the panel closed.
- **Somebody else saved a newer version:** the panel offers to compare, which opens the file view.
- **Narrow screens:** the panel takes the place of the canvas, with its buttons always in view.
- **Reduced motion:** the panel appears without sliding, and no dot or bar moves. The words and the clock still tell what goes on.

## Acceptance criteria

- Deploying to an environment where the application already runs takes two choices: **Deploy…** and **Deploy to Production**.
- Cancel returns to the design with every unsaved change, and creates no version.
- The review names the version, the place, every service that changes and what stops.
- It works by keyboard, and nothing overflows at 390 px.

## Limits

- Local Docker and Kubernetes keep their separate review step, inside the panel. Their blocks don't show what changes.
- Local Docker and Kubernetes still open Operate after the last button, without progress for each block.
- A block has no output of the service yet. That is the next step.

## Evidence

`npm --prefix src/Web run test:e2e -- Sqlite --azure-environment` covers the Azure panel against a simulated Azure. The Applications journeys cover local Docker. The Kubernetes journeys were updated but not run. The unit tests of the rollout cover when each step begins. These screenshots use made-up data.

![The deploy panel beside the design](panel.png)

![A deployment in progress](progress.png)

![A service that failed](failed.png)

![Unsaved changes](unsaved.png)

![The panel on a phone](phone.png)
