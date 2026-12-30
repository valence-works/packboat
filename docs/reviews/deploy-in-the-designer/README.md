# Deploy in the designer

30 December 2026. The owner approved this from a [mockup](https://claude.ai/artifact/LYVzaYvC7jducAoYqYfA18) that shows the whole design. It is built in four steps: the deploy panel, progress on the blocks, live output per service, and a new details panel in Operate. This page describes the first step.

**User:** a developer who changed a design and wants it running, without losing sight of what they changed.

**Before:** **Deploy…** saved a version and opened another page. Azure had a second form after that, where people chose the version and the environment again. Cancel went to the list of applications.

**Journey:** choose **Deploy…** in the design. A panel opens at the right, beside the canvas. It names the place, shows what changes for each service, and asks only for what is missing. **Deploy to Production** starts it. Cancel, the cross, Escape and the browser's Back button all return to the same design.

## Decisions

- **A panel and not a dialog.** A dialog covers the blocks that the review is about. The palette and the details make room, and the canvas can't be edited while the panel is open.
- **Opening the panel saves nothing.** With unsaved changes, the button says **Save version 2 and review**, so a version only appears when somebody continues.
- **The place is filled in** when a link names it, when the application already runs in Azure, or when there is only one. **Change** shows the others. Otherwise the panel asks.
- **Azure needs no form of its own.** The check starts as soon as the place is known. Another place or public address checks again.
- **Blocks take part in the review.** For Azure, each block says whether it is new, changes or stays the same. Choosing a block scrolls the panel to that service.
- **There is no Deploy tab.** Deploying is something people do in the design. Links to deploy a version still work: they open the design with the panel.
- **Typed secrets stay** while somebody looks at the design or another Azure environment, and leaving asks first. They aren't stored.

## States

- **Unsaved changes:** what continuing saves, and as which version.
- **The design isn't ready:** the message appears in the design, where it can be solved, and the panel stays closed.
- **Azure is still being read, or the check fails:** a message, and **Check again**.
- **The environment in a link is gone:** the panel says so and nothing is chosen. When the last environment disappears while the panel is open, the draft stays.
- **The file view is open:** Packboat reads the file first, so the canvas beside the panel shows it. A mistake in the file keeps the panel closed.
- **Somebody else saved a newer version:** the panel offers to compare, which opens the file view.
- **Narrow screens:** the panel takes the place of the canvas, with its buttons always in view.
- **Reduced motion:** the panel appears without sliding.

## Acceptance criteria

- Deploying to an environment where the application already runs takes two choices: **Deploy…** and **Deploy to Production**.
- Cancel returns to the design with every unsaved change, and creates no version.
- The review names the version, the place, every service that changes and what stops.
- It works by keyboard, and nothing overflows at 390 px.

## Limits

- Local Docker and Kubernetes keep their separate review step, inside the panel. Their blocks don't show what changes.
- After **Deploy to Production**, Operate opens. The next step keeps people in the designer.

## Evidence

`npm --prefix src/Web run test:e2e -- Sqlite --azure-environment` covers the Azure panel against a simulated Azure. The Applications journeys cover local Docker. The Kubernetes journeys were updated but not run. These screenshots use made-up data.

![The deploy panel beside the design](panel.png)

![Unsaved changes](unsaved.png)

![The panel on a phone](phone.png)
