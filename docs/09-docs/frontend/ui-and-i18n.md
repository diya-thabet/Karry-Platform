---
title: "Frontend: UI components, themes and languages"
area: architecture
tags: [tutorial, frontend, ui, tailwind, i18n, rtl, accessibility]
source: "packages/ui, packages/i18n"
status: draft
last_updated: 2026-12-11
---

# UI components, themes and languages

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

## Design system

Styles use **Tailwind CSS**. Shared components are in `packages/ui`. Reuse them; do not make a second button.

| Need | Component |
|---|---|
| actions | `Button`, `Menu` |
| input | `TextField`, `SelectField`, `Checkbox`, `QuantityInput`, `SignaturePad` |
| lists | `DataTable`, `ListDetailPage`, `StatusChip` |
| layout | `PageHeader`, `Card`, `StatCard`, `Breadcrumbs` |
| over the page | `Dialog`, `Drawer`, `Sheet`, `useToast` |
| states | `EmptyState`, `ErrorState`, `UpgradeCard`, `PageSkeleton` |
| hidden values | `MaskedValue`, `SensitiveValue` |

Look at them in Storybook: `pnpm --filter @karry/ui storybook`.

## Themes

There are three themes: **light**, **dark**, and **outdoor** (high contrast for sunlight). Colors come from tokens in `theme/tokens.ts`. Use token classes (such as `text-text-muted`, `bg-surface`), never a fixed color, or the theme breaks.

## Languages

| Code | Language | Direction |
|---|---|---|
| `fr` | French (default) | left to right |
| `en` | English | left to right |
| `ar` | Arabic | **right to left** |
| `emk` | Malinké (Latin) | left to right |
| `nqo` | Malinké (N'Ko script) | **right to left** |

```mermaid
flowchart LR
    key["code: t of a key"] --> cat["packages/i18n/src/catalogs/lang.json"]
    cat --> txt["text shown"]
```

Rules:

- **Never write visible text directly in a component.** Use `const { t } = useTranslation()`.
- Add each key to **all** catalogs. `nqo` is generated from the Latin Malinké file by `tools/i18n/nko_from_latin.py`.
- Check with `pnpm --filter @karry/i18n check:catalogs`.
- For right to left, use *start/end* classes (`ms-`, `me-`, `text-start`) and not left/right.
- Dates and numbers use `intlLocale(language)`.
- `pnpm build:pseudo` builds with stretched fake text, to find strings that are not translated or that do not fit.

## Accessibility

Components must work with a keyboard and a screen reader. `pnpm --filter @karry/ui test:a11y` checks the stories. On tablets, buttons are **large** because people wear gloves.
