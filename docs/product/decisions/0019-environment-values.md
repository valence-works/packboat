# 0019 · Application file and values per environment

**Status** · The owner approved the [design](https://claude.ai/artifact/XLrBhEohv5jnNNF62HGWkQ) (private to the owner, summarized here) on 25 December 2026. Values per environment come first, then their use on Azure, then the YAML file. This replaces the sentence "No additional public file format is proposed" in [decision 0009](0009-application-definitions.md). The rest of 0009 stands.

## The rule

The application decides which settings exist. An environment only fills them in. It cannot add a name, or change a service, image, connection or public address.

- A setting in a saved version has a default, or none. Without a default, each environment must supply a value, and a deployment there is refused until it does.
- An explicit value in the environment wins over the default. An empty value is a value. Clearing the field returns to the default. The screen cannot enter an empty value yet; the API can.
- Values belong to one application in one environment and have their own version numbers. Saving is refused when someone saved in between.
- An environment keeps a value whose name the newest application version dropped, because an earlier version may still be deployed there. It cannot add a value for such a name, so an old version that still misses one can no longer be deployed there.
- A version with secrets keeps their names only. Values for secrets are refused.

## Deployments

A review resolves the values once, shows each one with its origin, and seals them. Values saved afterwards do not change a sealed review or a running deployment. A deployment records the application version and the settings version it used. If Packboat can tell that the values it started with are missing, **Shared settings** for that environment stays closed. It can't always tell, so the portal and the local runner have to be the same version, and a restored portal database has to include these values. The Azure target adds the exact secret versions, so that a rollback restores all three.

Local Docker uses the values of a named environment. The Local default, Kubernetes and the Linux web server have no named environment, so they use defaults and refuse a version that needs more. **Shared settings** and **Shared secrets** keep working on running local deployments and are separate from these values.

## Copies and size

An environment also decides how many copies of each service run and how large each copy is. The application says nothing about it. Both are saved with the values, share their version number, and are recorded in the Azure release, so a rollback restores them.

- A service that names neither runs one copy with 0.5 cores and 1 GB, as before. Settings and releases saved earlier keep meaning that.
- 1 to 30 copies. Azure allows 1000, but every copy costs money all the time, and the review shows the total. The number is fixed. Scaling with the load is not part of this.
- 0.25 to 4 cores in steps of 0.25, always with 2 GB per core. Container Apps [offers nothing else](https://learn.microsoft.com/azure/container-apps/containers#allocations) without reserved machines. Packboat stores both numbers, because another target may allow other combinations.
- A service that keeps files runs one copy. More are refused when somebody chooses them, and again in the review, because a newer version can start to keep files.
- Visitors move to a new version when all its copies are ready. Azure already calls a revision healthy when one is.
- Local Docker, Kubernetes and the Linux web server ignore copies and size. The screen says so.

More copies only help a service that keeps nothing in its own memory. An ASP.NET Core application has to share its data protection keys between copies, or people get signed out and forms fail. Packboat can't see that, so the guide warns about it.

They sit on the same screen as the values, below the settings, because the question is the same: how does Production differ from Staging? A separate page would hide half of the answer. Fields in the composer would suggest that they belong to the application.

## The file

One YAML file describes the application, and a smaller one describes its values in one environment. The [format](../../application-file.md) covers everything a saved version holds. The saved version stays the source. A file is another way to write it, so canvas and file always show the same design, and a save from either side makes a version.

- **Nothing is ignored.** An unknown name, a repeated name, a YAML reference or a tag is an error with its line number.
- **Values are text.** `1.10` stays `1.10` and `yes` stays `yes`. A name with nothing behind it has no default. `""` is empty text. `null` and `~` are refused, because they could mean either.
- **Images are exact.** A tag is looked up and the file then shows the tag and the digest. If they disagree, Packboat asks which one was meant. Otherwise somebody who raises a tag and forgets the digest keeps running the old image. The tag is only a label in the saved version.
- **An environment’s file names its application and environment.** Uploading the values of Staging into Production is refused.
- **Applying a file saves nothing.** It fills in the canvas or the column, and the usual checks and Save follow. When somebody saved the application in between, Packboat shows the difference with the newest version. The person then decides line by line and saves on top of it. For the values of an environment, the changes of both join. Where both changed the same value, Packboat shows the other one before it is replaced.
- **Comments are not kept.** The screen says so before they disappear. Keeping them would mean storing the text as well as the data, and the two could disagree.

Differences from the approved example:

- An environment doesn’t name a database server. The server belongs to the environment itself, and all its applications share it.
- `public` is not in the file yet, because a saved version doesn’t hold it. Somebody chooses the public service in the Azure review.
- `prefix` is always required for a database, because Packboat always fills in the separate settings. `connection` adds one setting with the complete connection string.

The editor is a plain text field. A code editor would add a large dependency for colors and suggestions, while the errors come from the server either way. Syncing with Git, or letting Git lead, is a separate, later decision.

## Earlier design

The [configuration proposal of 2 December](https://github.com/valence-works/packboat/pull/81) covers a different level: the settings of features inside an image that Packboat builds. Its principles carry over. An override is explicit, false, zero and empty are not a reset, a review shows where a value comes from, and Packboat never picks a production resource by itself. Selecting features and binding one connection to several of them inside an image stay with issues [#75](https://github.com/valence-works/packboat/issues/75) to [#79](https://github.com/valence-works/packboat/issues/79).

## Journey

A deployment manager has a version that runs in Staging and wants to know what Production still needs. **Environment values** in an application shows each setting once, with its default and one column per environment. A column says how many values are needed. Each column saves by itself, keeps unsaved work in the others, and offers to reload after a conflict. Unsaved changes can be discarded per environment. Only people who can deploy see this screen. Without settings or environments it says what to add first. Alternatives were a page per environment, which hides the comparison, and editing inside the composer, which mixes the shape of the application with the values of one environment.
