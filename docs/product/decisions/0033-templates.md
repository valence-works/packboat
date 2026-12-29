# 0033 · Templates are application files

28 December 2026. Owner approved the [design of templates and the shared gallery](https://claude.ai/artifact/X7jiMCFbQG6xw7rKvPNWu5) up to and including adding templates to an open design. The public gallery waits until other people use Packboat. [The format](../../application-file.md#a-file-as-a-template).

## One format

- **A template is an application file with a `template` part.** People and AI tools can write it, Git can hold it, and every check of an application file counts for it too. There is no second format to keep in step.
- **A setting without a default is the question.** `ask` only adds words. So a template can't ask for something that the application doesn't have.
- **Packboat keeps the file as somebody sent it**, with its comments, and reads it again on every use. Older files have to stay readable for that, as they do for application files. One that this Packboat can't read shows why, and doesn't hide the others.
- **A removed template keeps its version number and nothing else.** A new one with the same name goes on counting, so `basedOn` never mistakes it for the old one.
- **Its own templates are files in the program.** One of the organization with the same short name replaces it, so a team can adapt one without a new name.

## What people get

- **The digest in a template counts, even when its tag has moved.** When somebody edits an application, Packboat refuses that difference, because it can't know which of the two they mean. A template gets old, and then the image that it was tried with is the safe one.
- **Using a template from the list always makes a new application.** It refuses a name that is in use, unlike saving a file, which adds a version. A mistake can't change an application that runs.
- **An application remembers its template**: the name, and what it says about settings and secrets. That is a copy, so removing the template takes no help away. Later versions keep it.
- **An image that this Packboat can't reach doesn't stop somebody from saving a template.** It may be meant for another one. Using it says which image is the problem, and lets you choose another.

## In a design that is open

- **What comes along gets free names.** A second Redis becomes `redis-2`, and gets its own password. The names are ordinary ones, so somebody can change them.
- **A template can share a database server of the design, and that is the first choice.** A server costs money in Azure. Each program still gets its own database and account on it, as `grafana_2` when the name is taken.
- **An application doesn't remember which templates were added to it.** The words about secrets show while you add it, and not again when you deploy.

## Instead of the service gallery

- **The gallery is gone, because it did the same with its own format.** It read descriptions that only an operator could install, and it could add services but not ask for a setting. Its sample is now a [template](../../../samples/orders/README.md).
- **The image catalog stays.** It says what an image needs and offers, and helps with every image that somebody adds.
- **Packboat still reads an operator's catalog file with gallery parts in it**, and ignores those. An update must not stop a server because of them. Such an entry in the catalog no longer fills in its first profile: whoever adds it sees the settings and chooses the values, and whether it restarts by itself.

## Rights

- **`applications:read` shows the list, and `applications:edit` everything else.** A template holds the settings of an application, and those have the same limit everywhere.
