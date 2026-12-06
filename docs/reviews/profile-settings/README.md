# Sparse build profile settings

[Packboat #77](https://github.com/valence-works/packboat/issues/77) · [Approved direction #75](https://github.com/valence-works/packboat/issues/75) · [Build plan editor #73](https://github.com/valence-works/packboat/pull/73)

## Developer journey

A developer starts with packages selected in a build plan and enables Jint for the intended shell. The feature card shows **Using defaults** and the developer can proceed to **Manifest → Resolve build manifest**. A declared missing build value appears beside the feature and opens the existing Configuration destination. The developer can inspect or override one setting there and use **Reset to inherited value** to remove only that property. They can return to Features or the Manifest with the same shell and draft. A deployment-supplied setting is identified beside its feature and has no build input.

The existing Configuration destination keeps optional settings out of the enable-and-review path. It preserves the advanced raw editor and the shell selector. A default is shown as package metadata when available. Legacy requirements that the archive cannot substantiate are disclosed and left to host verification. Malformed guided JSON stays available for correction or discard, and the draft preserves parsed values through review and reload. The same build permission gates edits and review. A failed review keeps the draft. Changing or resetting a field only changes the draft and the developer still initiates a new review explicitly.

Acceptance is a signed-in developer enabling published Jint without tuning, reviewing an export with no Jint settings, and verifying the resulting image. Exercise keyboard enable, a narrow viewport, adding and resetting an override, draft reload, explicit zero and invalid JSON recovery. Check API refusal of a missing declared input, an incompatible value and a runtime-supplied value. Inspect stored JSON for explicit false, zero, empty and permitted null, case, other shells and unknown keys.

## Published metadata and runtime

The reproduction uses the published Feedz archive **Elsa.Expressions.JavaScript.Jint 4.0.24-preview**. Its SHA-512 is `f8a754d4cd533872cbc8b6b282fbe4908dceb4a0e47488005c03d47225877d5c17c2063b5897a5925b0d4976e714528297e0209cfa3ea3a9e8e182e35f26827d`. The NuSpec points to Elsa Foundation `54671c514e66bd303ecae710ad282067ee683e5d`, which pins the manifest generator to `0.0.1-preview.8`. The 1.0 manifest maps its feature to `JavaScriptJintEngine` and marks `MaxInputBytes`, `MaxInputDepth`, `MaxInputNodes`, `MaxResultBytes`, `MaxResultDepth`, and `MaxResultNodes` required. Each declaration has `extensions.nullable: false`, empty validation and no `defaultValue`. The compiled feature has native initializers for all six and declares no author requirement for them. The original reporter's uploaded artifact checksum was unavailable for comparison. [Published archive](https://f.feedz.io/elsa-workflows/elsa-4/nuget/v3/packages/elsa.expressions.javascript.jint/4.0.24-preview/elsa.expressions.javascript.jint.4.0.24-preview.nupkg) · [Pinned Foundation feature](https://github.com/elsa-workflows/elsa-foundation/blob/54671c514e66bd303ecae710ad282067ee683e5d/essentials/src/Expressions/JavaScript/Jint/JintFeature.cs) · [Generator pin](https://github.com/elsa-workflows/elsa-foundation/blob/54671c514e66bd303ecae710ad282067ee683e5d/Directory.Packages.props#L34)

The generator combines explicit requirements with non-nullability and an undiscovered default. It can also report `false` for a non-nullable boolean initialized by native code. Foundation's live catalog uses a separate reader that tries to construct the feature for inspection. Packboat reads assembly metadata from the archive and keeps those uncertainties distinct from confirmed declarations. A declared default is explanatory. The plan stores the developer's JSON as authored. An ambiguous legacy requirement without corroborating package metadata is shown as unconfirmed, with host verification still required. [Pinned generator logic](https://github.com/elsa-workflows/elsa-specifications/blob/6d7b677e482833c0a087561239f8fc87064c6341/src/Elsa.Specifications.PackageManifest.Generator.Core/Generation/SettingDiscoveryService.cs) · [Default resolver](https://github.com/elsa-workflows/elsa-specifications/blob/6d7b677e482833c0a087561239f8fc87064c6341/src/Elsa.Specifications.PackageManifest.Generator.Core/Generation/SettingDefaultValueResolver.cs) · [Foundation live catalog](https://github.com/elsa-workflows/elsa-foundation/blob/54671c514e66bd303ecae710ad282067ee683e5d/essentials/src/Modularity/Nuplane/Services/ManifestHintReader.cs) · [Upstream publication tracked in #6](https://github.com/elsa-workflows/elsa-specifications/issues/6)

The native witness loaded DLL SHA-256 `a9ac744538018e3ee81b103665ae335b8b13ecb8c823ec116d79c3b7be208960` from that archive and evaluated `6 * 7` to `42` in both shells. The default shell reported a 5-second timeout, 10,000,000 statements, and depth 64. The configured shell used quoted depth `"42"` in preference to shell configuration depth 21, honored the explicit zero statement limit, and retained the 5-second timeout on explicit JSON null. CShells 0.0.31 skips null feature assignments. Packboat preserves permitted null and empty collections in the reviewed JSON. The host owns how those values bind. The signed-in build verifies stock-host activation from the reviewed image. The separate witness directly inspects Jint options and invokes its evaluator. [Native witness](../../../tests/profile-settings-native/Program.cs) · [CShells configuration](https://github.com/valence-works/cshells/blob/b7611aadb49789d3b282749df18ffe68d0eacec5/src/CShells/Configuration/ConfigurationHelper.cs) · [Native binder](https://github.com/valence-works/cshells/blob/b7611aadb49789d3b282749df18ffe68d0eacec5/src/CShells/Features/FeatureConfigurationBinder.cs)

## Signed-in local qualification

| Step | Evidence |
| --- | --- |
| Reproduce the reported failure | On `23a5f08`, the browser blocked submission and focused the empty **Max input bytes** control from the published archive. [Baseline](jint-before.png) |
| Enable and review | On the branch integrated with `c1ea39c`, keyboard activation produced **Using defaults**. The developer went straight to Manifest. The archive had the published package checksum and `"JavaScriptJintEngine": true`. [Desktop](jint-after.png) · [390 px viewport](jint-after-mobile.png) |
| Verify the resulting image | The normal build action exercised stock-host startup and shell activation with networking disabled. [Build record](jint-verified-build.png) |
| Override and reset | Explicit zero survived a disable, reload, and re-enable. The browser then removed it using Reset, checked clearing a numeric value, inspected an explicit null, corrected malformed raw JSON, and reviewed a new plan with an empty Jint settings object. The API regression compares a prior exported archive byte for byte after a subsequent review. [Override](jint-override.png) · [Plan, build, and reset receipt](jint-receipt.json) |

## Explicit-null conformance

The first conformance case uses Capability Standard draft revision `94c427cc5f80f2de1e79acfd3872ea8a09a26803` to compare authored configuration with the effective host setting. In the signed-in Jint build profile, explicitly setting `ExecutionTimeout` to null keeps the key and its JSON value through reload and export. Reset removes the key from a new review. The previous null plan stays byte-for-byte identical. The initial default-backed plan enables Jint without authoring a timeout. The regular signed-in API fixture also reviews a nullable setting and removes it in a second review while retaining explicit false, zero, empty values and unrelated settings. It validates an explicit authored requirement independently of nullability and preserves the unknown status of an ambiguous legacy requirement.

The native witness compares explicit null with omission on the same published Jint assembly and CShells version. Its configured and reset shells keep identical sibling overrides and both bind a five-second timeout. The authored plan preserves the distinction. The pinned host cannot carry that distinction into the effective timeout, so an explicit-null portable runtime mapping for this setting is unsupported. A mapping that requires effective null must refuse this projection. Elsa continues to apply its native binding.

### Recorded qualification

The focused browser and API run used Packboat commit `701d9b6c95ab836ed62a4806e9a3d98f09ac1f76` and the four published archives listed below. `PACKBOAT_JINT_ARCHIVES` pointed to those inputs, and `PORTAL_BROWSER_EXECUTABLE` pointed to local Chrome.

```sh
node tests/slice.mjs Sqlite --profile-settings
```

The receipt records the verified default-backed build, the separate null and reset plan IDs, and the byte-for-byte comparison of the earlier null plan after reset. The earlier Jint receipt documents the original qualification. [Explicit-null browser receipt](jint-explicit-null-receipt.json) · [Original qualification receipt](jint-receipt.json)

The native run used the three witness files preserved in `c9fd082f9b215c587297f4279ca7f5e0ce1cbde7`. Those files are identical in the browser-tested revision. From `tests/profile-settings-native`, restore and run the pinned witness.

```sh
dotnet restore Witness.csproj --source "$PACKBOAT_JINT_ARCHIVES" --source https://api.nuget.org/v3/index.json
dotnet run --no-restore --project Witness.csproj
```

| Native shell | Authored `ExecutionTimeout` | Effective timeout | `6 * 7` |
| --- | --- | --- | --- |
| `default` | Omitted, Jint enabled with defaults | 5 seconds | `42` |
| `configured` | Explicit JSON null | 5 seconds | `42` |
| `reset` | Omitted in the reset fixture, sibling overrides retained | 5 seconds | `42` |

All three shells activated and evaluated successfully. [Native witness JSON output](jint-explicit-null-native.jsonl)

## Reproduce the checks

The focused browser check uses a directory containing the published Jint 4.0.24-preview, JavaScript Core 4.0.17-preview, Expressions Core 4.0.28-preview and Primitives 4.0.28-preview archives. The browser uploads these as explicit selections. With the normal README prerequisites installed, set `PACKBOAT_JINT_ARCHIVES` to that directory. The regular browser suite exercises the signed-in API regression with a controlled package. The focused run exercises it alongside real Jint review and verification.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --profile-settings
(cd tests/profile-settings-native && dotnet restore Witness.csproj --source "$PACKBOAT_JINT_ARCHIVES" --source https://api.nuget.org/v3/index.json && dotnet run --no-restore --project Witness.csproj)
```

Declared secret or sensitive inputs are excluded from optional configuration and rejected in authored build settings. Unknown settings and packages without usable metadata retain the raw JSON path. Environment-specific binding of other runtime inputs belongs to the existing [#79](https://github.com/valence-works/packboat/issues/79) and [#78](https://github.com/valence-works/packboat/issues/78) work. Upstream metadata publication and the native null behavior remain separate follow-ups. Raw malformed JSON can be corrected while the editor is open. Browser storage retains the most recent valid draft.

The focused regression selects an additional package that declares an existing input runtime-only. The new draft snapshot retains the selection and unrelated values while removing both spellings of that input. API review rejects the same input even when another package declares the same feature ID first. The protected manifest remains usable when its optional assembly metadata exceeds the inspection limit.

The browser restores valid pending edits and remembered overrides from a draft with malformed stored keys. The API rejects declared runtime inputs in both supported feature-array forms. It rejects entries mixing direct settings with a `Settings` wrapper before storing a plan. [Browser and API regression](../../../tests/profile-settings.mjs)

The reviewed JSON keeps authored spelling and values inside the standard `CShells` and `Shells` envelope required by the image builder. After integrating [#94](https://github.com/valence-works/packboat/pull/94) at `82dc313`, the signed-in browser loaded a draft with a large integer in an unknown shell setting, edited and reset an unrelated guided field, and verified the integer's exact digits in the reviewed archive. The existing draft revision guard and package discovery controls are present in this integration. [Guided-edit receipt](jint-receipt.json) · [Browser and API regression](../../../tests/profile-settings.mjs)
