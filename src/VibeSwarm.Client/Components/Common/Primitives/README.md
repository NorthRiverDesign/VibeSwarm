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

## Which one

| For | Use |
|---|---|
| Action or link that looks like one | `Button`, `CloseButton`, `TitleAction` |
| Menu | `MenuButton` + `Menu` + `MenuItem`, `RowActionsDropdown` for a row's ⋯ |
| Rows | `GroupedList` + `ListRow`; `ExpandableRow` or `ListItem` for other shapes; `SwitchRow` |
| Panel | `Card`, `AccordionSection` in an `Accordion`, `ModalDialog` |
| Views | `Tabs` + `Tab` |
| Form | `Field` around `TextInput`, `TextAreaInput`, `SelectInput`, `NumberInput`; `CheckField`; `SearchBox` |
| Layout | `Stack` (column), `Inline` (row), `PageHeader`, `SectionHeader` |
| Text | `Note` (small), `Toned` (body size), `HelpText`, `Badge`, `FactList` |
| State | `Alert`, `Toast`, `EmptyState`, `LoadingSpinner`, `Spinner`, `Meter`, `SkeletonLoader` |

A native `<input>` takes `class="@Css.Control"` when it needs an element reference, a prevented
default, or a number bound as you type.

Spacing, text and layout utilities (`mb-5`, `fw-medium`, `min-w-0`) still appear on pages.
