using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System.Threading.Tasks;
using Task = System.Threading.Tasks.Task;
using System.Text.RegularExpressions;
using VSLangProj;
using System.Windows.Forms;

namespace SsRefactor
{
    internal sealed class ConvertToObservablePropertyCommand
    {
        public const int CommandId = 0x0100;
        public static readonly Guid CommandSet = new Guid("4E923D07-D7C1-4133-B05E-6AD24116262B");
        private readonly AsyncPackage package;

        private ConvertToObservablePropertyCommand(AsyncPackage package, OleMenuCommandService commandService)
        {
            this.package = package;
            var menuCommandID = new CommandID(CommandSet, CommandId);
            var menuItem = new OleMenuCommand(this.Execute, menuCommandID);
            menuItem.BeforeQueryStatus += MenuItem_BeforeQueryStatus;
            commandService?.AddCommand(menuItem);
        }

        public static ConvertToObservablePropertyCommand Instance { get; private set; }

        public static async Task InitializeAsync(AsyncPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            Instance = new ConvertToObservablePropertyCommand(package, commandService);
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
                if (HasAnyProperty(selectedText))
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

        // Returns true if at least one property is found in the selection
        private bool HasAnyProperty(string selectedText)
        {
            // Use PropertyRegexHelper to check for any property
            return PropertyRegexHelper.MatchProperty(selectedText) != null;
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

            // Check for observable property attribute + field
            var currentLineText = textDoc.CreateEditPoint().GetLines(cursorLine, cursorLine + 1).Trim();
            var prevLineText = cursorLine > 1 ? textDoc.CreateEditPoint().GetLines(cursorLine - 1, cursorLine).Trim() : string.Empty;
            var nextLineText = textDoc.CreateEditPoint().GetLines(cursorLine + 1, cursorLine + 2).Trim();
            bool isAttribute = currentLineText.StartsWith("[");
            bool isField = System.Text.RegularExpressions.Regex.IsMatch(currentLineText, @"^(private|protected|internal|public)\s+.*;\s*$");
            bool prevIsAttribute = prevLineText.StartsWith("[");
            bool nextIsField = System.Text.RegularExpressions.Regex.IsMatch(nextLineText, @"^(private|protected|internal|public)\s+.*;\s*$");

            // If cursor is on attribute and next line is a field, return both
            if (isAttribute && nextIsField)
            {
                return currentLineText + "\n" + nextLineText;
            }
            // If cursor is on field and previous line is an attribute, return both
            if (isField && prevIsAttribute)
            {
                return prevLineText + "\n" + currentLineText;
            }
            // If cursor is on a single-line auto-property, return just that line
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

                // 1. Check for CommunityToolkit.Mvvm reference
                var project = dte.ActiveDocument?.ProjectItem?.ContainingProject;
                if (project != null && !ProjectHasMvvmToolkitReference(project))
                {
                    var result = VsShellUtilities.ShowMessageBox(
                        this.package,
                        "This project does not reference CommunityToolkit.Mvvm. Would you like to add it now?",
                        "SsRefactor",
                        OLEMSGICON.OLEMSGICON_WARNING,
                        OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                    if (result == 6) // Yes
                    {
                        try
                        {
                            dte.ExecuteCommand("View.PackageManagerConsole");
                            dte.ExecuteCommand("NuGetPackageManagerConsole", "Install-Package CommunityToolkit.Mvvm");
                        }
                        catch
                        {
                            var openNuget = VsShellUtilities.ShowMessageBox(
                                this.package,
                                "Could not launch NuGet Package Manager Console. Please install CommunityToolkit.Mvvm manually.\n\nWould you like to open the NuGet Package Manager for this project now?",
                                "SsRefactor",
                                OLEMSGICON.OLEMSGICON_WARNING,
                                OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
                                OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                            if (openNuget == 6) // Yes
                            {
                                try
                                {
                                    System.Windows.Forms.Clipboard.SetText("CommunityToolkit.Mvvm");
                                    dte.ExecuteCommand("Project.ManageNuGetPackages");
                                    VsShellUtilities.ShowMessageBox(
                                        this.package,
                                        "The NuGet Package Manager is now open. Switch to the 'Browse' tab and paste (Ctrl+V) 'CommunityToolkit.Mvvm' into the search bar. The package name has been copied to your clipboard.",
                                        "SsRefactor",
                                        OLEMSGICON.OLEMSGICON_INFO,
                                        OLEMSGBUTTON.OLEMSGBUTTON_OK,
                                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                                }
                                catch
                                {
                                    // If this fails, do nothing further
                                }
                            }
                            return;
                        }
                        // After attempting install, re-check reference
                        if (!ProjectHasMvvmToolkitReference(project))
                        {
                            var openNuget2 = VsShellUtilities.ShowMessageBox(
                                this.package,
                                "CommunityToolkit.Mvvm could not be added automatically. Please install it manually before converting to [ObservableProperty].\n\nWould you like to open the NuGet Package Manager for this project now?",
                                "SsRefactor",
                                OLEMSGICON.OLEMSGICON_WARNING,
                                OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
                                OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                            if (openNuget2 == 6) // Yes
                            {
                                try
                                {
                                    System.Windows.Forms.Clipboard.SetText("CommunityToolkit.Mvvm");
                                    dte.ExecuteCommand("Project.ManageNuGetPackages");
                                    VsShellUtilities.ShowMessageBox(
                                        this.package,
                                        "The NuGet Package Manager is now open. Switch to the 'Browse' tab and paste (Ctrl+V) 'CommunityToolkit.Mvvm' into the search bar. The package name has been copied to your clipboard.",
                                        "SsRefactor",
                                        OLEMSGICON.OLEMSGICON_INFO,
                                        OLEMSGBUTTON.OLEMSGBUTTON_OK,
                                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                                }
                                catch
                                {
                                    // If this fails, do nothing further
                                }
                            }
                            return;
                        }
                    }
                    else
                    {
                        VsShellUtilities.ShowMessageBox(
                            this.package,
                            "CommunityToolkit.Mvvm must be installed before you can convert to [ObservableProperty].",
                            "SsRefactor",
                            OLEMSGICON.OLEMSGICON_WARNING,
                            OLEMSGBUTTON.OLEMSGBUTTON_OK,
                            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                        return;
                    }
                }

                // 2. Detect if containing class is not partial
                var classText = GetContainingClassText(textDoc, sel);
                if (classText != null && !IsPartialClass(classText))
                {
                    var result = VsShellUtilities.ShowMessageBox(
                        this.package,
                        "The class must be declared as partial to use [ObservableProperty]. Would you like to make it partial?",
                        "SsRefactor",
                        OLEMSGICON.OLEMSGICON_WARNING,
                        OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                    if (result == 6) // Yes
                    {
                        MakeClassPartial(textDoc, classText);
                    }
                    else
                    {
                        return;
                    }
                }

                // Ensure using statement for CommunityToolkit.Mvvm.ComponentModel exists
                var doc = dte.ActiveDocument;
                var textDocObj = doc?.Object("TextDocument") as TextDocument;
                EditPoint docStart = textDocObj?.StartPoint.CreateEditPoint();
                EditPoint docEnd = textDocObj?.EndPoint.CreateEditPoint();
                string docText = docStart?.GetText(docEnd) ?? string.Empty;
                string usingStatement = "using CommunityToolkit.Mvvm.ComponentModel;";
                if (!docText.Contains(usingStatement))
                {
                    // Always insert at the very top
                    EditPoint insertPoint = textDocObj.StartPoint.CreateEditPoint();
                    insertPoint.Insert(usingStatement + "\n");
                }

                // Loop through all property blocks and convert each
                var blocks = PropertyRegexHelper.ExtractPropertyBlocks(selectedText);
                var convertedFields = new List<string>();
                var skippedProperties = new List<string>();
                foreach (var block in blocks)
                {
                    // Check if block is fully commented out
                    var blockNoWhitespace = block.Replace("\r", "").Replace("\n", "").Trim();
                    bool isSingleLineComment = blockNoWhitespace.StartsWith("//");
                    bool isMultiLineComment = blockNoWhitespace.StartsWith("/*") && blockNoWhitespace.EndsWith("*/");
                    if (isSingleLineComment || isMultiLineComment)
                    {
                        skippedProperties.Add(block);
                        continue;
                    }
                    var propInfos = PropertyRegexHelper.ExtractAllProperties(block);
                    bool anyConverted = false;
                    foreach (var propInfo in propInfos)
                    {
                        if (propInfo != null && propInfo.NoMatchReason == null)
                        {
                            // Always use the public property name to generate the observable field
                            var fieldName = "_" + char.ToLowerInvariant(propInfo.PropertyName[0]) + propInfo.PropertyName.Substring(1);
                            var attributes = new List<string> { "[ObservableProperty]" };
                            foreach (var dep in propInfo.DependentProperties)
                            {
                                attributes.Add($"[NotifyPropertyChangedFor(nameof({dep}))]");
                            }
                            var output = string.Join("\n", attributes) + "\nprivate " + propInfo.Type + " " + fieldName + ";";
                            var indent = PropertyRegexHelper.GetLeadingWhitespace(block);
                            var indentedOutput = string.Join("\n", output.Split('\n')).Replace("\n", "\n" + indent);
                            convertedFields.Add(indent + indentedOutput);
                            anyConverted = true;
                        }
                    }
                    if (!anyConverted)
                    {
                        // Always add the original block to skipped list
                        skippedProperties.Add(block);
                    }
                }
                // If no blocks were detected, preserve the original selection as skipped
                if (blocks.Count == 0 && !string.IsNullOrWhiteSpace(selectedText))
                {
                    skippedProperties.Add(selectedText);
                }
                string finalOutput = string.Join("\n\n", convertedFields);
                string skippedOutput = "";
                if (skippedProperties.Count > 0)
                {
                    skippedOutput =
                        "\n\n// =======================================================\n" +
                        "// === The following properties could NOT be converted ===\n" +
                        "// =======================================================\n" +
                        string.Join("\n\n", skippedProperties);
                }
                string combinedOutput = string.IsNullOrWhiteSpace(finalOutput) ? skippedOutput : (finalOutput + skippedOutput);
                if (!string.IsNullOrWhiteSpace(combinedOutput))
                {
                    sel.Delete();
                    sel.Insert(combinedOutput);
                }
                if (skippedProperties.Count > 0)
                {
                    VsShellUtilities.ShowMessageBox(
                        this.package,
                        $"Some properties could not be converted to [ObservableProperty] fields. Please review them manually. They have been reinserted at the end of the conversion.",
                        "SsRefactor",
                        OLEMSGICON.OLEMSGICON_WARNING,
                        OLEMSGBUTTON.OLEMSGBUTTON_OK,
                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                }
                else if (string.IsNullOrWhiteSpace(finalOutput))
                {
                    VsShellUtilities.ShowMessageBox(
                        this.package,
                        "Could not convert selected properties to [ObservableProperty] fields.",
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

        // Helper: Get the text of the containing class
        private string GetContainingClassText(TextDocument textDoc, TextSelection sel)
        {
            var point = sel.ActivePoint;
            var editPoint = textDoc.CreateEditPoint();
            editPoint.MoveToPoint(point);
            // Search backwards for class declaration
            string classText = null;
            int linesToCheck = 50; // Reasonable limit
            for (int i = 0; i < linesToCheck && editPoint.Line > 1; i++)
            {
                editPoint.LineUp();
                var lineText = editPoint.GetLines(editPoint.Line, editPoint.Line + 1);
                if (Regex.IsMatch(lineText, @"class\s+[a-zA-Z0-9_]+"))
                {
                    classText = lineText;
                    break;
                }
            }
            return classText;
        }

        // Helper: Check if class is partial
        private bool IsPartialClass(string classText)
        {
            return Regex.IsMatch(classText, @"partial\s+class");
        }

        // Helper: Make class partial
        private void MakeClassPartial(TextDocument textDoc, string classText)
        {
            var editPoint = textDoc.StartPoint.CreateEditPoint();
            int totalLines = textDoc.EndPoint.Line;
            for (int i = 1; i <= totalLines; i++)
            {
                var lineText = editPoint.GetLines(i, i + 1);
                if (lineText.Contains(classText.Trim()))
                {
                    var newText = Regex.Replace(lineText, @"class", "partial class");
                    var replacePoint = textDoc.CreateEditPoint();
                    replacePoint.MoveToLineAndOffset(i, 1);
                    replacePoint.Delete(lineText.Length);
                    replacePoint.Insert(newText);
                    break;
                }
            }
        }

        // Helper: Check if project has CommunityToolkit.Mvvm reference
        private bool ProjectHasMvvmToolkitReference(EnvDTE.Project project)
        {
            var vsProject = project.Object as VSProject;
            if (vsProject != null)
            {
                foreach (Reference reference in vsProject.References)
                {
                    if (reference.Name == "CommunityToolkit.Mvvm")
                        return true;
                }
            }
            return false;
        }
    }
}
