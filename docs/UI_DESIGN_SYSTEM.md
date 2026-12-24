# UI design system

Everything is in `RMS/wwwroot/css/rms.css` and `RMS/wwwroot/js/rms.js`. Bootstrap supplies the grid, menus, drawer and dialog behaviour; the look is ours.

## Principles

1. Quiet surfaces, one strong colour. White panels on a light canvas, thin borders, shadows only on things that float.
2. The page title says where you are; the primary button says what you can do. One primary button per page.
3. Business words. "Reporting manager", not "Manager ID".
4. Nothing decorative that looks clickable. No screen before it works.
5. Colour never carries meaning alone: a status has a dot and a word.

## Tokens

| Token | Value | Use |
|---|---|---|
| `--brand` | `#204191` | Logo blue: primary buttons, links, active menu |
| `--gold` | `#DFB002` | Logo gold: the active menu marker. Never text |
| `--ink` / `--text` / `--muted` | `#162036` / `#3A465D` / `#5D6980` | Headings / body / secondary |
| `--surface` / `--canvas` | `#FFFFFF` / `#F4F6FA` | Panels / page |
| `--line` / `--line-strong` | `#E2E7EF` / `#C9D1DE` | Dividers / inputs |
| `--success`, `--warning`, `--danger` | `#0F6B46`, `#825400`, `#B0251C` | Each with a `-soft` background |
| `--radius` | 10px, 7px for small parts | |

Contrast of text on its background is at least 4.8:1. Type is Segoe UI Variable with system fallbacks: 1.5rem page title, 1.02rem section title, .9rem body, with aligned numerals.

## Layout

- Sidebar of 248px, collapsible to icons; the choice is remembered. Below 992px it slides in.
- Top bar: menu button, company, search (Ctrl+K), notifications, profile.
- Below 768px, tables become cards. Each cell needs a `data-label`.
- Pages outside the application use `_AccountLayout`: sign-in, change password, candidate upload, and errors for people who are not signed in. The content stands beside a brand panel (`_AccountPanel`). `ViewData["Wide"]` gives the content more room; `PanelTitle` and `PanelText` replace the panel text, which is written for staff, on pages for candidates. The panel is a band below 992px, has no text below 768px, and is left out on a phone held sideways. Its drawing is the chip and arc of the logo; the content comes first in the document.
- A sub-page has a link back to its list above the title, in place of breadcrumbs. Longer trails will use breadcrumbs when a third level exists.

## Components

| Need | Use |
|---|---|
| Page title, description, buttons | `<page-header>` |
| Form field with label, hint and error | `<field asp-for="Form.Name" hint="..." />`, kinds text, password, date, time, textarea, select, switch |
| Status | `<status>` |
| Icon | `<icon name="users" />`, from the Lucide sprite |
| Sortable column | `<th sort="name">` |
| Short form beside a list | A button with `data-drawer`, a form with `data-drawer-form`; the handler uses `SaveDrawerAsync` |
| Filters that apply at once | A GET form with `data-auto-submit` |
| Confirmation | `data-confirm` on the form, or on one of its buttons |
| Message after an action | `Toast("Saved.")` |
| Paging, empty list | `_Pager`, `_Empty` |
| Choosing an employee | `_EmployeePicker`, works by keyboard |
| Loading | Skeleton in the drawer |
| Where a record stands | `_Stages` |
| Approval history | `_ApprovalTimeline` |
| Changes to a record | `_History` |
| Action that needs a reason | `_ReasonForm` in the drawer |
| Vacancy numbers | `_VacancyCounts` |
| Field that depends on another | `data-show-when="Form.HiringType=Replacement"` |
| Rows added by the user | `data-repeat` with a `<template>` |
| Resume preview | `_ResumePreview` in a drawer with `data-drawer-size="wide"` |
| Activity of a candidate or application | `_Timeline` |
| Rating from 1 to 5 | `_Rating` |
| Part of a form that depends on a value | `data-load` with `data-load-with` |
| Pipeline board | `.board`. A drop opens the form of that step |
| Week of appointments | `.calendar`, a list on phones |
| Records side by side | `.compare` |
| Chart | `_Chart` with a `ReportChart`, and `_ChartScripts` at the end of the page |

## Charts

- Bars only, on one axis. Time runs from left to right; everything else is a horizontal bar, so that names can be read.
- One series is brand blue. Several take `--series-1` to `--series-4` in that order and have a legend. These colours are for charts only and differ from the status colours.
- The table with the same figures stands below. A chart never carries information alone.
- A tooltip is drawn in the canvas (`renderMode: 'richText'`), because the Content-Security-Policy allows no inline style.
- Less than a tenth of a day is shown as "<0.1", never as 0.

## Writing

- Sentence case. Buttons are verbs: "Save employee", not "Submit".
- An error says what to do: "The last working date cannot be before the date of joining."
- An empty list says why it is empty and offers the next step, if the user may take it.
- Dates as `23 Dec 2026, 05:35 PM`, Indian time.

## Accessibility

Skip link, one `h1` per page, labels tied to fields, errors tied to inputs and marked with `aria-invalid` by `<field>`, visible focus, focus on the first invalid field, icon buttons with names, reduced motion respected.

## Before calling a screen done

Look at it at 1440, 1280 and 375 pixels wide. Check long names, an empty list, an error, a user without permission, and the browser console.
