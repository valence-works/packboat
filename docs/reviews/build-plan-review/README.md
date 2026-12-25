# Build Plan review journey

Architecture review of main `5284f238765dfc8603dc172ef2b19b99e786862c` for the first #76 increment. A developer has selected one or more packages and wants to inspect the proposed build. The developer can choose features, add genuinely required values, and explicitly submit the plan. [#76](https://github.com/valence-works/packboat/issues/76) · [#77](https://github.com/valence-works/packboat/issues/77) · [Approved Build Plan navigation](../build-plan/README.md)

## Architecture and requirements

| Input or state | Existing authority and effect |
| --- | --- |
| Confirmed build setting | PackageFeatures classifies declarations from the archive and corroborating assembly metadata. ProfileSettingValidation checks authored values across shells, including activated dependencies, native precedence and reset semantics. The review endpoint refuses missing authored values before it queues a plan. The browser displays the validator's diagnostic. |
| Default or unconfirmed requirement | A missing discoverable default and non-nullability do not establish an authored value requirement. The existing Features cards disclose unknown metadata. Configuration remains available for explicitly chosen overrides. The browser never inserts a package default into the draft. |
| Explicit null, zero, false or empty value | #77 preserves authored values and reset-to-omission in the draft and export. The pinned CShells/Jint witness shows that stored null and effective native binding can differ. The review surface cannot promise runtime equivalence. |
| Runtime or secret input | Use the existing runtime-input refusal, with no request for a build value. The deployment review and approved target binding own runtime readiness. [#78](https://github.com/valence-works/packboat/issues/78) · [#79](https://github.com/valence-works/packboat/issues/79) |
| Project, draft and artifact | Build permission, project revision, originating plan, CSRF, package identities and size limits retain their existing server gates. Review queues manifest resolution, and building remains an explicit later action. |

This increment reuses the saved draft, existing sections and exact review endpoint. The browser can show a missing base image, empty package selection, metadata loading, and incomplete or invalid local settings. A failed submission stays on Review with the server message and access to Configuration. The server uses the first non-secret declaration when selected archives share a feature ID and combines secret declarations. The missing-input browser check uses an unambiguous archive. Resolving conflicting declarations remains a contract question for #77 and #79. [Server validation](../../../src/Portal/ProfileSettingValidation.cs) · [Metadata combination](../../../src/Portal/PackageFeatures.cs) · [Review endpoint](../../../src/Portal/ProfileEndpoints.cs) · [#77 conformance](../profile-settings/README.md) · [Open upstream metadata issue](https://github.com/elsa-workflows/elsa-specifications/issues/6)

## Interaction choice

| Layout | Sketch | Decision |
| --- | --- | --- |
| Next action on the current page | Selected packages or Features → **Review build plan** → selected inputs and **Resolve build manifest** | Use this layout. A default-backed or existing draft has a short path. Feature selection and Configuration remain available for intentional changes. |
| Mandatory sequence | Packages → Features → Configuration → Review | Each stage would require a visit even for packages with no selectable features or overrides. It would also add a separate progression state alongside the existing draft and URL. |

On desktop, the next action sits beside the section heading. At narrow widths, actions wrap with the primary action first. Moving to Review is navigation only and focuses the review heading. The Review section explains what submitting does, lists exact package selections and shows available recovery actions. Empty selections link back to packages. Missing base images use project settings or point to the owner. Incomplete JSON and edits remain in the draft and link to Configuration. Navigation preserves the existing section URLs, draft, reload and browser history.

After selecting a package in discovery, the previous shortest path was three actions, **Done**, **Manifest**, and **Resolve build manifest**. The direct path is two, **Review build plan** and **Resolve build manifest**. From Features the shortest path remains two actions. The new label makes the goal visible without opening another editor. These counts describe the interaction paths.

## Signed-in verification

| Scenario | Evidence |
| --- | --- |
| Go from selected packages to review | An Owner followed **Review build plan** from discovery and from the selected package list with zero plan, build or publication requests while navigating. The fixture retained Hello 0.1.0 and the Decisions prerelease. It exercised keyboard focus, reload, Back, a superseded review response and the resolved image's HTTP endpoint. [Selected packages](screens/packages-desktop.png) · [Composition build and publication receipt](composition-receipt.json) |
| Enable published Jint 4.0.24-preview with defaults | The signed-in Developer enabled Jint, used **Review build plan** without opening Configuration, then resolved and built the pinned package set. The export enabled Jint without authored tuning. [Original Features screen](../profile-settings/jint-after-mobile.png) · [Features with the next action at 390 px](screens/features-390.png) · [Build and export receipt](jint-receipt.json) |
| Inspect the selected versions | Review listed the exact package IDs, versions and source labels at desktop and 320 px. At 320 px the version sits below the package name and source. [Desktop](screens/review-desktop.png) · [320 px](screens/review-320.png) |
| Repair a missing confirmed input | A synthetic manifest declared one build setting required. Review rejected the missing value, displayed the shell and setting beside **Edit configuration**, and returned to the draft with unrelated settings intact. [Required setting](screens/required-setting.png) |
| Keep draft validation and publication separate | The focused profile scenario checked malformed JSON, explicit null, reset to omission, historical exports, runtime-input refusal and native build verification. The focused onboarding scenario checked the empty selection, missing base image and configuration return path, then built locally and reviewed publication separately. |

The focused SQLite scenarios ran against disposable local portal, Keycloak and Docker fixtures. The 320 px evidence used Chrome viewport emulation. The draft's review remains distinct from approval or deployment. Shared runtime connection selection and target-specific readiness remain in the broader #76 work.
