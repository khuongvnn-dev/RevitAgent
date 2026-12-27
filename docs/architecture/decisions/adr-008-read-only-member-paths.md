# ADR-008: Read-only member paths in `model_query_elements`

- **Date:** 2026-11-27, extended 2026-12-27 (decision 8)
- **Status:** Accepted
- **Relaxes:** the owner decision of 2026-11-25 "fixed read tools, no query language", for read-only member paths only

## Context

- **First use case:** measure how far viewports and views are off on sheets. That needs the viewport box center and outline, the view title (label) outline, the placed view's crop box and scale, and the titleblock extents. No fixed read tool returns these values, and one new tool per value does not scale.
- **RevitLookup study.** RevitLookup auto-invokes every parameterless, non-void `Autodesk.Revit` method and keeps that safe with about 110 hand-written Disable/Defer rules. For example, `Document.Close()` is deferred by a single rule (`DocumentDescriptor.cs:55` in the version studied); one missed rule would close the user's model.
- An AI-driven reader cannot depend on a list of known-bad members: every Revit version adds members that no list has seen yet.

## Decisions

1. **Member paths inside the existing `fields` array.**
   - Entries of `model_query_elements` `fields` that start with `@` are member paths: `@*` (list readable members), `@A.B.C` (read a value), `@A.B.*` (list a nested object's members). Plain entries (parameter names, BuiltInParameter names, `Name`) work as before.
   - No new MCP tool: 67 tools, 18 in the core profile. The tool schema gains one sentence; the details live in the docs.
   - Still excluded: writes, transactions, arbitrary code, and method arguments. The only exception is the hand-written `BoundingBox` descriptor: `@BoundingBox` (no view), `@BoundingBox(owner)` (the element's owner view), `@BoundingBox(active)` (the active view, active document only).
   - This is consistent with safety principle 5 (no tool runs arbitrary code): the agent names members, it cannot pass code or arguments.
2. **Allowlist, not denylist.**
   - Readable: public instance members declared on types in `Autodesk.Revit.DB` or a sub-namespace: properties with a public getter and no index parameters; methods with zero parameters, a non-void return, not generic, named `Get`/`Is`/`Has`/`Can` followed by an uppercase letter or the end of the name.
   - A property redeclared without a public getter (`ElementType.Name` has only a setter over `Element.Name`) resolves to the nearest base declaration that has one, which must pass the same policy. Properties are read through the getter method only; a setter is never invoked.
   - Refused: members declared on `System.Object` (`GetType`, `GetHashCode`) or on `Autodesk.Revit.ApplicationServices` / `Autodesk.Revit.UI` types. `[Obsolete]` members are skipped.
   - Why: members we have never seen are refused by default, and zero-argument `Get`/`Is`/`Has`/`Can` is the Revit API's query convention.
3. **Defence in depth on top of the allowlist (not the primary guard).**
   - A hard deny of names that start with Close, Save, Delete, Set, Dispose, Regenerate, Reload, Export, Print, Open, Load, Unload, Purge, Synchronize, Relinquish, Commit, Rollback, Start, Create, New, Add or Remove, at a word boundary (the next character is uppercase, a digit, `_` or the end): `Settings` and `CreatedPhaseId` stay readable, `SetValue` and `StartPoint` do not.
   - A deny of geometry return types (`GeometryElement`, `GeometryInstance`, `Solid`, `Mesh`, `Face`, `Edge` and their arrays and collections): geometry is out of scope.
   - No transaction is ever opened and no setter is invoked.
4. **Bounded, per-field results.**
   - At most 6 member segments (plus an optional trailing `*`), 200 members per listing, the first 50 items of a collection, depth-limited nesting.
   - A 30 s time budget per call for all member paths, checked between evaluations (a started Revit call cannot be interrupted).
   - Each field returns `{value, type}` or `{error: {code, message}}` with `invalid_path`, `not_found`, `member_not_allowed`, `threw`, `null`, `budget_exceeded` or `calculating` (a calculated flow or pressure soon after a change, which could hang Revit). A per-field error never fails the whole call.
5. **Explicit units.** Converters return feet plus `mm` for points, boxes, outlines and curves, `{id, name}` for ids, names for enums. The result carries `member_paths_note`: viewport and sheet values are paper space, a view crop box is model space.
6. **The policy is pure BCL code in Contracts.** The path parser and the policy are in `src/RevitAgent.Contracts/Bridge/MemberPaths.cs`, linked into the Bridge as source (like `CommandSafety.cs`) and unit-tested without Revit (`tests/RevitAgent.Tests/Bridge/MemberPathTests.cs`). The Revit-side reader and converters are in `src/RevitAgent.Bridge/Tools/MemberReader.cs`.
7. **Own implementation; RevitLookup / LookupEngine is not reused.**
   - The Bridge ships zero third-party DLLs (ADR-004 decision 4: conflicts with other add-ins in the same Revit) and keeps one source tree for net48 and net8.
   - Their output formats and safety model (denylist, auto-invoke) differ from ours, and RevitAgent uses its own formats (ADR-006).
   - No RevitLookup code was copied. Only ideas were taken: a descriptor for `get_BoundingBox(view)` and typed value converters.
8. **Also in filters, groups and totals (2026-12-27).**
   - `filters`, `group_by` and `totals` take member paths through the same reader and the same policy; `@*` is refused there. A refused member fails the call instead of one field, and so does a spent time budget: a total of a part would look like the whole.
   - `Connector` has a converter (state, shape, sizes in mm). Sets of the API that are no `ICollection` (`ConnectorSet`) are counted.
   - A plain decimal number carries `unit: "internal (ft, ft2, ft3, rad)"`, because the API gives no unit with it.
   - A path goes through a list of plain API objects (`GetLayers.Width`): each item is read with the same policy, limits and time budget. Lists of elements are left out, so a path cannot fan out over the model.
   - The policy did not change. `RevitApiMembersTests` holds it against the metadata of Revit 2022 to 2026: every readable method is a `Get`/`Is`/`Has`/`Can` question, the ones with a write verb later in the name were reviewed one by one, and a new one fails the test until it is reviewed.

## Consequences

- Agents can read many more values without new tools; `@*` makes them discoverable.
- Some useful members stay unreachable: methods with arguments, geometry, members on non-DB types, and names caught by the deny (for example `StartPoint`).
- Getters can still be slow or throw. Per-field errors and the time budget contain that; one slow Revit call can still run past the budget.
- Results depend on the Revit version: member sets differ per year.
- Reflection output is less curated than the fixed tools' output.
- Reviewers must keep the policy in Contracts (pure BCL) and `MemberPathTests` green; widening what is readable means changing `MemberPaths.cs` and its tests.
- Live verification on Revit is pending.
