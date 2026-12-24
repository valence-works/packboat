# One place to understand application inputs

A designer needs to know what a workload provides, what it needs and which choices are still open. An operator needs to review the same facts before granting access.

* **Design** — Start with a registry image or inspect an application requirements file. Use the same input summary in the service inspector and on the requirements path. Describe an unmodified image through the owner catalog. Keep raw variables for manual configuration. Show a setting's name, help, type and declared image default. Editing creates an override. Reset omits it. Secrets are deployment inputs.
* **Deploy** — Keep the file selected while choosing a placement. Report unsupported semantics, missing access and incompatible images explicitly. A preview is informational. Only an authorized review can enable deployment. Preserve the existing runner and operator checks. Show connection sharing and per-consumer overrides before confirmation.
* **Operate** — Reopen the receipt with the reviewed source and the actual assignments. Keep disconnected or uncertain states explicit and allow refresh.

A separate editor for each ecosystem would duplicate validation and invite conflicting configuration. Use adapters with a shared internal view instead. Keep image identity, manifest identity and operator approval distinct. Never infer a host setting from a package name. A file cannot grant access or install a provider.

Check with the two real shared and split exports, an independent descriptor, a manual image and broker matching. Verify keyboard operation, narrow layouts, empty and invalid inputs, stale approvals and the absence of secret values in saved versions and receipts. No cloud changes.
