# Capability configuration by exception

**Status:** Product direction approved 2 December 2026; technical contract and UI are proposals for review, not shipped behavior. [Epic #75](https://github.com/valence-works/packboat/issues/75) · [Architecture gate #79](https://github.com/valence-works/packboat/issues/79) · [Build Plan #72](https://github.com/valence-works/packboat/issues/72) · [Related design PR #73](https://github.com/valence-works/packboat/pull/73).

## Product outcome

A developer selects packages and useful capabilities, configures only what differs from defaults, and reviews the exact resulting artifact inputs. A deployment operator supplies shared infrastructure connections for an intended environment and reviews any exceptions. The user should not need to understand feature implementation boundaries to perform routine setup.

Features are still stable, individually inspectable implementation units. Capability groups/profiles are selection conveniences over actual versioned feature identities, not runtime transactions or implicit copies of features.

## Existing evidence and reuse

At repository revision `09a9cd70aba1d591926c95f03a4f6bcda5f34c84`:

- [ProfileEditor](https://github.com/valence-works/packboat/blob/09a9cd70aba1d591926c95f03a4f6bcda5f34c84/src/Web/src/builds/ProfileEditor.tsx) stores package IDs and shell settings together; review hands that snapshot to the existing plan command.
- [FeatureSettings](https://github.com/valence-works/packboat/blob/09a9cd70aba1d591926c95f03a4f6bcda5f34c84/src/Web/src/builds/FeatureSettings.tsx) renders required flags directly, conflates null and omission when displaying values, exposes every enabled feature's controls, and offers a raw JSON fallback.
- [PackageFeatures](https://github.com/valence-works/packboat/blob/09a9cd70aba1d591926c95f03a4f6bcda5f34c84/src/Portal/PackageFeatures.cs) reads Elsa package manifests and falls back to assembly metadata without executing package code in the portal. The projection retains only part of the source metadata.
- [ImageOperations](https://github.com/valence-works/packboat/blob/09a9cd70aba1d591926c95f03a4f6bcda5f34c84/src/Runner/ImageOperations.cs) writes shell settings as an input file. Those immutable build inputs must not contain actual connection credentials.

There is concrete upstream evidence. The [Elsa Runtime Composition & Configuration program](https://github.com/elsa-workflows/elsa-foundation/issues/1959) has delivered the named persistence resource path, explicit per-feature overrides, runtime/EF-tooling agreement and a bounded profile/planner/file bridge. [Specification 173](https://github.com/elsa-workflows/elsa-foundation/blob/bb0796cc1bc87e30553f83e48d3873f8808bf59c/specs/173-shared-persistence/spec.md) and [CShells #134](https://github.com/valence-works/cshells/issues/134) demonstrate the post-dependency-resolution settings preparation seam. [Elsa #6345](https://github.com/elsa-workflows/elsa-foundation/issues/6345) addresses the distinct lifecycle of workflow-facing service integrations. Do not duplicate either program or require independent compatible hosts to depend on Elsa.

The package generator conflates non-nullability and undiscovered defaults with authored requirements; this is independently tracked in [elsa-specifications #6](https://github.com/elsa-workflows/elsa-specifications/issues/6). Confirm the exact consumed archive, host behavior and metadata provenance before claiming the screenshot's cause is fully resolved.

## Architectural boundaries

| Concept | Owner/lifecycle | Example |
| --- | --- | --- |
| Package/archive | Immutable selected version, content hash, source; existing build plan | Elsa persistence package |
| Feature | CShells activation; precise dependency closure | A workflow persistence feature |
| Capability/profile/group | Versioned declaration of supported user-facing selections | Persistence, JavaScript; approved starter profile |
| Setting | Feature-owned native binding and defaults | Execution timeout |
| Requirement | Logical consumer slot with typed compatibility and stage | Persistence data source |
| Infrastructure resource | Existing logical/placed/registered resource graph; environment-specific realization as applicable | PostgreSQL instance |
| Connection | Named, scoped access descriptor referencing resource/endpoint and authorization/secrets | Primary application database |
| Binding | Consumer slot to compatible logical/default or concrete connection | Workflow instances use primary database |
| Secret | Authorized reference resolved by supported target/host, never an image ingredient | Database credential |

Reuse [decision 0001](../product/decisions/0001-independent-hosts.md), [decision 0002](../product/decisions/0002-system-identities.md), [connected-system API](../api/connected-system.md), [template contract](../deployment-template-contract.md) and [Deployment Blueprint #50](https://github.com/valence-works/packboat/issues/50). A database server may expose more than one connection, database or authorization role. A shared data source is not necessarily a shared connection object, transaction or schema. Do not fabricate a graph edge when only a package reference exists.

### Resolution and precedence

Keep the authored draft sparse. Use presence checks for every override, not truthiness or null-coalescing. A known default is explanatory; an unknown default is not a missing required user value. Separate required author input, nullable/type constraints, legitimate runtime provision and default provenance. An explicit false, zero, empty value or permitted null is not a reset. Reset removes the property. Preserve unknown imported settings and applicable native source precedence. Genuine explicit requirements and invalid overrides must still fail at their appropriate stage. Legacy ambiguous metadata receives a version-aware fallback with honest uncertainty and host verification, not a blanket disable-validation switch.

Resolve the selected feature dependency closure through authoritative contracts before identifying applicable requirements. Explicit consumer binding > explicitly designated compatible default for the relevant role and scope > unresolved. Never silently select a production resource or infer physical compatibility from a string type. Group assignment is an editing convenience that writes explicit bindings, not another persistent inheritance level. Conflicting native settings must be reported for review, not silently rewritten. One authoritative resolver (or proven-equivalent host-native projection) supplies review and execution, not independent JS and server interpretations.

### Illustrative intent — not an accepted wire format

A build profile might express the following nonsecret intent. IDs here are illustrative; resolved feature names, logical requirement roles and exact config paths must come from the reviewed host adapter.

```yaml
composition:
  selectedCapabilities: [workflows, javascript, persistent-workflows]
  featureOverrides: {}
  requirements:
    - id: primary-persistence
      kind: relational-data-source
      provider: postgresql
      resolutionStage: deployment
    - id: diagnostic-persistence
      kind: relational-data-source
      provider: postgresql
      resolutionStage: deployment
  defaultRequirement: primary-persistence
  exceptions:
    diagnostics: diagnostic-persistence
```

A separate environment configuration associates these logical slots with authorized connection IDs and secret handles. Review records their scope, version, provenance and destination mapping, not secret values. A runtime projection uses the existing Elsa resource model and supported target mechanism if qualified; other host adapters can supply equivalent declarations. Names, shape, scope/storage and mappings are decisions for #79, not an instruction to add a YAML parser, another manifest format or a generic dependency solver.

### Artifact and deployment flow

1. Discover metadata from exact selected archives; maintain provenance and explicit unknowns; no package execution on the portal.
2. Resolve capabilities/features and validate overrides. Check applicable build-stage requirements, identify deployment-stage requirements without requiring environment credentials.
3. Freeze reviewed nonsecret native settings, requirement intent and selected metadata/package identity alongside existing artifact inputs. Continue the existing plan/build/verify/publish chain.
4. At deployment review, resolve logical slots in the selected environment, validate compatible resource scope/authorization and reference revisions, show missing or ambiguous inputs, then admit only the reviewed change through existing operation controls. Keep old artifact identity unchanged.
5. Materialize configuration via a supported host/target runtime mechanism; never copy credential material into image layers, exported manifests, browser drafts, operation projections or diagnostic logs. Refuse unsupported targets/layouts rather than substituting baked credentials. Test runtime and tooling identity on the same supported layout. Treat reference rotation, reconnection and database moves as different operations; no automatic data relocation or migrations.
6. Observe actual readiness independently of planning, retain historical review/receipt, use stable IDs for graph consumers. A valid reference is not proof of connectivity.

## Interaction model

Default entry is the selected Packages section from #72. Directly revisiting one setting should not walk through an obligatory wizard; keep one draft, project and shell selection. A first-time setup can use the same destinations in recommended order.

| Destination | Primary decision/action | Technical detail on demand |
| --- | --- | --- |
| Packages | Choose exact package/source/version | Origin, hashes, transitive resolution |
| Capabilities | Choose meaningful supported starters and capabilities | Feature IDs, required/optional dependencies, manual activation |
| Integrations | Identify requirements and select/create named connection or plan a later environment binding | Default/explicit overrides, consumers, provider compatibility and authorization |
| Customization | Only change what needs tuning; show override count, using defaults | Metadata provenance, advanced settings, existing raw JSON, per-shell controls |
| Review | Resolve and inspect exact Build Manifest; build explicitly | Authored/effective differences, unresolved build inputs, deployment requirements separately |
| Deployment | Select environment; propose and confirm binding changes | Exact target, resource/version/secret references, constraints and retention |

Integrations is a task surface, not an invented connection status. During build it may merely describe unbound logical slots; during deployment concrete bindings are required where applicable. Show "uses default", "explicit override", "connection required", "unknown metadata", and "unsupported target" distinctly. Existing packages lacking richer metadata retain usable feature/JSON inspection. Select a feature so only its settings need render; default-backed Jint adds no mandatory inputs and can be reviewed immediately. When editing a shared connection, show its affected consumers and review impact without automatically applying changes. Preserve cancelled/invalid draft, stale review recovery, keyboard and responsive behavior, permissions and one shared application shell.

## Delivery and gates

| Stage | Issue | Evidence |
| --- | --- | --- |
| Correct omission semantics | [#77](https://github.com/valence-works/packboat/issues/77), [specifications #6](https://github.com/elsa-workflows/elsa-specifications/issues/6) | Actual Jint archive, default-backed activation, sparse reset/falsy/null round-trip, genuine required fields, server review and rendered screen |
| Architecture review | [#79](https://github.com/valence-works/packboat/issues/79) | Exact current dependency pins/native config, ownership decision, versioning, build/runtime target mapping, compatibility and security boundaries, bounded probe |
| Shared connection | [#78](https://github.com/valence-works/packboat/issues/78) | One real PostgreSQL connection shared among supported Elsa consumers, a supported exception, environment scope, runtime/tooling proof, same artifact across binding change, no secret leakage |
| Capability-first journey | [#76](https://github.com/valence-works/packboat/issues/76) | Annotated approved design, actual end-to-end browser task, recorded input/step reduction, readiness/permission/failure states; second-host proof or bounded adapter |
| Integrated acceptance | [#75](https://github.com/valence-works/packboat/issues/75) | Existing build/verify/publish and deployment qualification unchanged; checkpoint with actual PR/commit/test evidence |

Start #77 and #79 independently. Coordinate #72/PR #73; use the shared draft/navigation instead of a second portal. Design #76 can proceed alongside #79, but shared integration implementation follows the approved architecture and #78. #50/#51 can deliver their connected deployment slices independently. Defer broader #64/#67 UX; do not add an omnibus integration framework, catalog of connectors, billing, free-form canvas or new provisioning engine.

The owner has approved the product outcome and sequencing. #79 still needs a source-backed review of actual contract shape, ownership, injection and runtime constraints before implementation; visual choices follow AGENTS.md. Update decision register, roadmap, GitHub Project and checkpoint as reviewed and qualified. No claim of deployment or delivery is made by this proposal.
