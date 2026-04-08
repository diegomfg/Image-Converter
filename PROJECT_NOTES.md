# Project Notes

## Planned Features

- Project refactor / cleanup
  - Break up the large `MainWindow.xaml.cs` code-behind into a cleaner structure.
  - Separate preview logic, file-loading logic, PDF logic, and conversion logic into clearer units.
  - Make the architecture easier to read, maintain, and extend as more features are added.

- PDF page-range export
  - Add a PDF-only `Pages to export` input near the existing page controls.
  - Support simple page selections like `3`, `3,4,5`, and `2-5`.
  - Cap exports at 5 pages maximum per operation.
  - Export each selected page as a separate image file.
  - Use predictable filenames like `document-page-3.png`.

## Bugs / Follow-Up

- No open bugs recorded right now.

## Notes

- Keep PDF multi-page export separate from the image thumbnail tray for now.
- Preview zoom/pan is currently preview-only and does not affect export resolution.
