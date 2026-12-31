# Deploy in the designer

30 December 2026. The owner approved this from a [mockup](https://claude.ai/artifact/LYVzaYvC7jducAoYqYfA18) that shows the whole design. It is built in four steps: the deploy panel, progress on the blocks, live output per service, and a new details panel in Operate. All four are built.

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

## Live output

- **One bar below the design** shows the newest line. A press opens the drawer. It stays closed until somebody asks for it, or until a service fails: then it opens on that service.
- **Every service has its own output.** A press on a block, on a service in the panel or on a name in the drawer shows it, and all three mark the same service. Until somebody chooses, the drawer follows the service that is busy.
- **Three voices in one list:** what Packboat does, what Azure reports, such as getting the image, and what the program prints. Each line has the time since the deployment began. Problems are red. What Azure says about its own bookkeeping, such as the number of copies that Packboat fixes, stays out.
- **The list follows the newest line** until somebody scrolls up to read.
- **A managed PostgreSQL server shows no output,** because Azure doesn't give it. The drawer says so.
- **Output never stops a deployment.** When Azure doesn't answer, Packboat says once for each service that output is missing, and the deployment goes on.
- **Programs can print secrets.** Only people who may deploy see the output. Packboat keeps 200 lines of each service, for the last deployment to that environment only, and doesn't write them to its own log. When there are more, the oldest line of whoever says the most goes. A talkative program then doesn't push out what Azure or another copy says. The public API doesn't have them.

## Operate

- **The panel says what the name is:** an environment in Azure. Before, it said "Production · Azure" and people had to guess.
- **One status.** While a deployment, a rollback or a removal goes on, a dot in it moves.
- **The last seven days are a row of seven days.** A day is fine, degraded, down, or not checked. Without checks for a part of the day, its edge is dashed. Of a problem that lasted for days, Packboat only keeps the worst state, so each of those days says that. When the checks stop for less than an hour during a problem, the problem goes on across that time, and the row doesn't show that nobody checked. A mark in the day says the same as the color. The problems are listed below it.
- **The e-mail is a switch,** with what Azure charges for it. It asks for the address before it goes on.
- **Versions is a list** of which version is live, which one is on its way and which one somebody can go back to. A press on a version opens its design. After the newest three, the others are folded away. Shortly after a deployment that brought trouble, **Roll back** moves to the top of the panel instead.
- **Who, which request and removal** are folded away, because people need them seldom.
- **The output of the last deployment** is below the services, in the same drawer as in the design.
- **The canvas fills the window** and the panel scrolls on its own, as in the design.

## States

- **Unsaved changes:** what continuing saves, and as which version.
- **The design isn't ready:** the message appears in the design, where it can be solved, and the panel stays closed.
- **Azure is still being read, or the check fails:** a message, and **Check again**.
- **The environment has no PostgreSQL server:** the review says so and links to **Environments** in a new tab, so the design and the typed secrets stay.
- **A program can't work as it is designed:** Orchard Core that must set itself up on a database server, without a database, is refused in the review. Packboat only knows this about images in its own list.
- **The program runs, but its check fails:** the block says **Checking**, and the panel says which HTTP status the check gets and when Packboat gives up. A healthy program can answer that too while it starts, so the deployment doesn't fail sooner. When nothing answers, or Azure doesn’t say what did, the block keeps saying **Starting**.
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
- The drawer holds the output of the last deployment. It isn't a log of what a program prints after that.
- Azure documents the addresses of the output but not the exact form of the lines, so Packboat shows a line it doesn't know as it is.
- Azure's line about getting an image can come up to 13 seconds late. Lines that a program prints within the same millisecond can change places. Azure doesn't say whether a line came from stdout or stderr.
- A program that crashes more than 10 seconds after it answers its check, or more than 30 seconds after its start without a port, can still go live. Its status in Operate then shows that. [Why](../../product/decisions/0021-azure-rollout.md)
- Nobody can stop a deployment to Azure. One that can't work ends by itself after 6 minutes.
- Local Docker and Kubernetes have no drawer.

## Evidence

`npm --prefix src/Web run test:e2e -- Sqlite --azure-environment` covers the Azure panel against a simulated Azure. The Applications journeys cover local Docker. The Kubernetes journeys were updated but not run. The unit tests of the rollout cover when each step begins, and what is read, kept and dropped of the output. These screenshots use made-up data.

On 30 December 2026 the output was read from a real subscription, for a web service with two copies and a worker, in a good version and three bad ones. The last words of a program that stopped at once came through, no line came twice, and a deployment took 62 to 69 seconds. The run also showed that a crashing worker went live, that lines about containers were missing and that harmless lines were red. Those were fixed, and the same versions ran again on the same day. Every program that kept stopping was refused, after 128 and 164 seconds, and one that never answered after 397. A good version took 99 and 105 seconds, because a program now has to keep running first. None of 424 visits to the version before failed.

That second run also led to clearer lines: one line instead of Azure's 36 about a service that doesn't answer, and an ending for the services that were fine. The one line about a port that never answers was only tested with a simulated Azure.

On 31 December 2026 a third run confirmed that ending, the refusal of Orchard Core without its database, and what the panel says about a check that answers 404 or 503. Those versions were refused after 400 to 405 seconds, and none of 814 visits failed. Two texts changed after that run: the time until Packboat gives up is now counted from that line, and Azure's own repetition of a failing check is left out.

![The deploy panel beside the design](panel.png)

![A deployment in progress](progress.png)

![A service that failed](failed.png)

![The output of one service](output.png)

![Operate](operate.png)

![Operate when a service is down shortly after a deployment](operate-down.png)

![Unsaved changes](unsaved.png)

![The panel on a phone](phone.png)
