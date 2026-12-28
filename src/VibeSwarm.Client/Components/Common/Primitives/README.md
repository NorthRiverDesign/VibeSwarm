# UI primitives

The only components that name the CSS framework's own components (`btn-solid`, `list-group-item`,
`form-control`, `theme-danger`). To change framework, rewrite this folder and `site.css`.
`UiPrimitivesTests` fails when a page names one itself.

Three layers:

1. **Primitives** (here): one design element each, no app data.
2. **Functional components** (`Components/<Feature>`, `Shared`): app data drawn with primitives.
3. **Pages**: functional components in order, plus loading and saving.

## Rules

- Parameters say what something is (`Tone`, `Gap="Space.Small"`, `Variant`), never a class name.
  `Ui.cs` holds the class for each choice.
- `Class` is for where the element sits in its parent: margin, growth, width.
- Other attributes (`id`, `title`, `aria-*`, `data-*`) pass through to the root element.
- A primitive adds no wrapper element: menus, input groups and `site.css` depend on direct children.
- Missing a look? Add a parameter here instead of a class on the page.

## Heights

Nothing is drawn as an outlined box. Everything sits at one of five heights, and each has a fill
and a shadow in section 1 of `site.css` whose first layer is a hairline ring:

| Height | Fill | Shadow | Who |
|---|---|---|---|
| Page | `--bs-bg-body` | | the floor |
| Raised | `--vs-surface` | `--vs-shadow-raised` | `Card`, `GroupedList`, `Accordion`, `Composer` |
| Let in | `--vs-surface-field` | `--vs-shadow-field` | inputs, `Composer Inset`, `GroupedList Inset` in a padded card, code |
| Key | `--vs-surface-key` | `--vs-shadow-key` | secondary `Button`, the chosen `Tab` |
| Overlay | `--vs-surface-overlay` | `--vs-shadow-overlay` | `Menu`, `Toast`, floating bars |

- A panel is a `Card`, not a `<div>` with `border rounded`.
- One solid coloured thing per surface: the primary action, or a `StatusMark`. Badges and alerts
  are tints with readable words.
- Motion means live. `Spinner`, `SwarmLoader` and `WorkingText` stop when the work does. Anything
  else moves once, when it changes: a figure, a bar, a page. All of it runs on the `--vs-duration-*`
  tokens, which are zero under reduced motion.
- A project or provider brings its mark wherever a row names it, so it is found by colour.
- Titles, buttons and labels are in sentence case: "Create job", not "Create Job".

## Which one

| For | Use |
|---|---|
| Action or link that looks like one | `Button`, `CloseButton`, `TitleAction` |
| Menu | `MenuButton` + `Menu` + `MenuItem`, `RowActionsDropdown` for a row's ⋯ |
| Rows | `GroupedList` + `ListRow`; `ExpandableRow` or `ListItem` for other shapes; `SwitchRow` |
| Panel | `Card` (with a `PanelHeader` when it holds a tool), `AccordionSection` in an `Accordion`, `ModalDialog` |
| Who it is | `ProjectMark` (`Status` puts a dot on its corner, `Live` lets it pulse), `ProviderMark`, `MarkStack` for several at once |
| Writing a message or idea | `Composer` around a borderless textarea and a row of round buttons |
| Views | `Tabs` + `Tab` |
| Form | `Field` around `TextInput`, `TextAreaInput`, `SelectInput`, `NumberInput`; `CheckField`; `SearchBox` |
| Layout | `Stack` (column), `Inline` (row), `PageHeader`, `SectionHeader` |
| Text | `Note` (small), `Toned` (body size), `HelpText`, `Badge` (a state), `Chip` (a file, command or commit), `FactList`, `StatusLine` (short facts under a title, a dot between them) |
| State | `StatusMark` (how it went), `Alert`, `Toast`, `EmptyState`, `Meter`, `Sparkline` (the last few readings) |
| Not loaded yet | `SkeletonRows` for a list, `SkeletonLoader` for a card |
| Under way | `Spinner` in a row or button, `SwarmLoader` for an agent at work, `LoadingSpinner` for a page or panel, `WorkingText` for what is happening now |

A native `<input>` takes `class="@Css.Control"` when it needs an element reference, a prevented
default, or a number bound as you type.

Spacing, text and layout utilities (`mb-5`, `fw-medium`, `min-w-0`) still appear on pages.
