// Keep legacy MessageBox.Show call sites while routing every app dialog through
// the branded, dark-mode implementation.
global using MessageBox = LgcViewer.App.AppDialog;
