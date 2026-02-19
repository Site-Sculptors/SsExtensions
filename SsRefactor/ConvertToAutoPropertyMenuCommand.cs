using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System.Threading.Tasks;
using Task = System.Threading.Tasks.Task;

namespace SsRefactor
{
    internal sealed class ConvertToAutoPropertyMenuCommand
    {
        public const int CommandId = 0x0111;
        public static readonly Guid CommandSet = new Guid("4E923D07-D7C1-4133-B05E-6AD24116262B");
        private readonly AsyncPackage package;

        private ConvertToAutoPropertyMenuCommand(AsyncPackage package, OleMenuCommandService commandService)
        {
            this.package = package;
            var menuCommandID = new CommandID(CommandSet, CommandId);
            var menuItem = new OleMenuCommand(this.Execute, menuCommandID);
            menuItem.BeforeQueryStatus += MenuItem_BeforeQueryStatus;
            commandService?.AddCommand(menuItem);
        }

        public static ConvertToAutoPropertyMenuCommand Instance { get; private set; }

        public static async Task InitializeAsync(AsyncPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            Instance = new ConvertToAutoPropertyMenuCommand(package, commandService);
        }

        private async void MenuItem_BeforeQueryStatus(object sender, EventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var menuCommand = sender as OleMenuCommand;
            if (menuCommand == null)
                return;
            menuCommand.Visible = false;
            menuCommand.Enabled = false;
            try
            {
                var dte = await package.GetServiceAsync(typeof(DTE)) as DTE2;
                if (dte == null)
                    return;
                var textDoc = dte.ActiveDocument?.Object("TextDocument") as TextDocument;
                if (textDoc == null)
                    return;
                var sel = textDoc.Selection;
                if (sel == null || string.IsNullOrWhiteSpace(sel.Text))
                    return;
                string selectedText = sel.Text.Trim();
                if (PropertyRegexHelper.MatchProperty(selectedText) != null)
                {
                    menuCommand.Visible = true;
                    menuCommand.Enabled = true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in MenuItem_BeforeQueryStatus: {ex.Message}");
            }
        }

        private async void Execute(object sender, EventArgs e)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                var dte = await package.GetServiceAsync(typeof(DTE)) as DTE2;
                if (dte == null)
                    return;
                var textDoc = dte.ActiveDocument?.Object("TextDocument") as TextDocument;
                var sel = textDoc?.Selection;
                if (sel == null)
                    return;

                string selectedText = sel.Text;
                if (string.IsNullOrWhiteSpace(selectedText))
                {
                    // No selection: robustly extract the full property at the cursor
                    selectedText = PropertyRegexHelper.ExtractFullPropertyBlock(textDoc, sel.ActivePoint.Line);
                }
                else
                {
                    // Partial selection: try to expand to full property if not already
                    selectedText = PropertyRegexHelper.ExtractFullPropertyBlock(textDoc, sel.ActivePoint.Line);
                }
                if (string.IsNullOrWhiteSpace(selectedText))
                    return;

                var blocks = PropertyRegexHelper.ExtractPropertyBlocks(selectedText);
                var convertedFields = new List<string>();
                foreach (var block in blocks)
                {
                    var propInfo = PropertyRegexHelper.MatchProperty(block);
                    if (propInfo != null && propInfo.NoMatchReason == null)
                    {
                        var output = $"public {propInfo.Type} {propInfo.PropertyName} {{ get; set; }}";
                        var indent = PropertyRegexHelper.GetLeadingWhitespace(block);
                        convertedFields.Add(indent + output);
                    }
                }
                string finalOutput = string.Join("\n\n", convertedFields);
                if (!string.IsNullOrWhiteSpace(finalOutput))
                {
                    sel.Delete();
                    sel.Insert(finalOutput);
                }
                else
                {
                    VsShellUtilities.ShowMessageBox(
                        this.package,
                        "Could not convert selected properties to auto properties.",
                        "SsRefactor",
                        OLEMSGICON.OLEMSGICON_WARNING,
                        OLEMSGBUTTON.OLEMSGBUTTON_OK,
                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in Execute: {ex.Message}");
            }
        }

        /// <summary>
        /// Expands the selection to the full property block at the cursor, or expands a partial selection to the full property.
        /// </summary>
        private string ExpandSelectionToProperty(TextSelection sel, string selectedText = null)
        {
            var textDoc = sel.Parent as TextDocument;
            int cursorLine = sel.ActivePoint.Line;

            // If already looks like a full property, return as is
            if (!string.IsNullOrWhiteSpace(selectedText) && (selectedText.Contains("get;") || selectedText.Contains("get {")))
                return selectedText;

            // Check if the cursor line is a single-line auto-property
            var currentLineText = textDoc.CreateEditPoint().GetLines(cursorLine, cursorLine + 1).Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(currentLineText, @"\{\s*get;\s*set;\s*\}"))
            {
                return currentLineText;
            }

            // If selection spans multiple lines, expand as before
            var anchorLine = sel.AnchorPoint.Line;
            var activeLine = sel.ActivePoint.Line;
            var startLine = System.Math.Min(anchorLine, activeLine);
            var endLine = System.Math.Max(anchorLine, activeLine);

            // Expand upwards to find property start
            var totalLines = textDoc.EndPoint.Line;
            int propStart = startLine;
            for (int i = startLine; i >= 1; i--)
            {
                var lineText = textDoc.CreateEditPoint().GetLines(i, i + 1).Trim();
                if (lineText.Contains("public ") || lineText.Contains("private ") || lineText.Contains("protected ") || lineText.Contains("internal "))
                {
                    propStart = i;
                    break;
                }
            }
            // Expand downwards to find property end (look for closing brace or semicolon)
            int propEnd = endLine;
            bool foundEnd = false;
            for (int i = endLine; i <= totalLines; i++)
            {
                var lineText = textDoc.CreateEditPoint().GetLines(i, i + 1);
                if (lineText.Contains("}") || lineText.Contains(";"))
                {
                    propEnd = i;
                    foundEnd = true;
                    break;
                }
            }
            if (!foundEnd)
                propEnd = System.Math.Min(endLine + 2, totalLines); // fallback: a couple lines below

            // Get the full property text
            var editPoint = textDoc.CreateEditPoint();
            var propertyText = editPoint.GetLines(propStart, propEnd + 1);
            return propertyText.Trim();
        }
    }
}
