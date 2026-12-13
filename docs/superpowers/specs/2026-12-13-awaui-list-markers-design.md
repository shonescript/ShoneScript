# AwAUI shared layout list markers

## Intent

The built-in AwAUI browser page displays an ordered list, but its `1` and `2` markers are missing. The legacy component projection has list defaults; the shared `HtmlLayout` path used by the demo does not create marker draw items. Add marker generation to the shared layout path so HTML list semantics appear in the AwAUI renderer.

## Goals

- Render decimal markers for ordinary ordered lists (`<ol><li>…`) in the shared layout engine.
- Keep list item text and line layout intact, with markers placed in the default 40px list indentation.
- Make marker output available to every renderer consuming `HtmlLayoutResult`.

## Non-goals

- DPI or font-size changes.
- General CSS counters, custom `::marker` styling, or a complete implementation of every `list-style-type` value.
- Handwritten numbering in the AwAUI demo HTML.

## Approaches

1. Add marker draw items in the shared HTML layout engine. This fixes all consumers of the shared layout result and keeps markers aligned with the engine's text layout. **Selected.**
2. Add literal numbers to the demo page. This is a local workaround and leaves other HTML ordered lists without markers.
3. Route the demo back through the legacy component projection. This avoids implementing markers in the shared path and would make the demo exercise a different renderer.

## Constraints and implementation calls

- `BrowserShell` opts into `UseLayoutSurface`; its `HtmlAwAUILayoutSurface` paints `HtmlDrawItem` entries from `HtmlLayoutResult`.
- The legacy projection provides 40px ordered-list indentation and decimal styling, but the shared layout engine does not apply those defaults; it treats `<li>` as an ordinary block and emits no marker.
- Add the 40px default left padding for `<ol>` in shared layout and generate decimal marker text for its direct `<li>` children. Place marker text in that gutter so item content does not shift a second time. Keep marker and item bounds in CSS logical pixels.
- The built-in two-item list is the acceptance case. Keep the change focused on ordered-list decimal markers; other marker styles remain for later work.

## Open to the builder

Choose the smallest layout representation that paints the marker through existing renderer paths without changing the DOM text or shifting the item's content a second time. Add focused coverage for marker output and item text/layout. Run the repository's relevant verification commands after implementation.
