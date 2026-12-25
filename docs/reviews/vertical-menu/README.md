# One menu on the left

The owner didn't like two rows of links above every page and asked for a hierarchical, vertical menu. They approved this design from pictures of the running application on 25 December 2026.

- An area is a page itself, so **Applications** opens the applications and lists only its other pages. Nothing appears twice.
- An opened service lists its pages under **Build**. They used to be tabs above the page.
- **Settings** stands apart at the bottom and shows its pages once it is open.
- The space of the old header goes to the page, which matters most for the canvas.
- The menu can shrink to icons, which show the pages of their area on hover or keyboard focus. On screens up to 900 pixels wide it opens from a button and closes after a choice or with Escape.

![The composer with the menu](composer.png)

![The pages of an opened service](service.png)

![The menu on a phone, closed and open](phone.png)

`npm --prefix src/Web run test:e2e -- Sqlite --workspace-navigation` walks through the menu with the keyboard at 1440 and 320 pixels.
