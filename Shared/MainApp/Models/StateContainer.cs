using FRAMLab.Shared.MainApp.Services;
using System.Data;
using System.Globalization;
using System.Xml;

namespace FRAMLab.Shared
{
    public class StateContainer
    {
        private readonly IFMIDisplayConfigService fmiDisplayConfigService;
        private readonly IMetadataService metadataService;
        private readonly IUndoService undoService;
        private readonly AgentLevelService agentLevelService;
        private bool _agentsLevelsViewActive;
        private readonly IProjectDocumentService projectDocumentService;
        private readonly IFmiDefinitionService fmiDefinitionService;
        private readonly IFmiInterpreter fmiInterpreter;

        public StateContainer(
            IFMIDisplayConfigService fmiDisplayConfigService,
            IMetadataService metadataService,
            IUndoService undoService,
            IProjectDocumentService projectDocumentService,
            IFmiDefinitionService fmiDefinitionService,
            IFmiInterpreter fmiInterpreter,
            AgentLevelService agentLevelService)
        {
            this.fmiDisplayConfigService = fmiDisplayConfigService;
            this.metadataService = metadataService;
            this.undoService = undoService;
            this.projectDocumentService = projectDocumentService;
            this.fmiDefinitionService = fmiDefinitionService;
            this.fmiInterpreter = fmiInterpreter;
            this.agentLevelService = agentLevelService;
            this.agentLevelService.Bind(this);
        }

        //Done
        private string _selectedFn = "-1";
        //Done
        private string _selectedLabel = "";
        
        public bool showProperties = false;
        public bool showAspects = false;
        public bool showFMIProfile = false;
        public bool showMetadata = false;
        public bool showAgentsLevels = true;
        public string rightPanel { get; set; } = "";
        public string activeMode = "Basic";
        public bool showMetaDetail = false; //If false, this hides the -active and -equation columns in the Metadata table view - This data is now displayed in the Tooltip, so keep false
        public string showKeys = "";
        public string lastKey = "";
        public int cycleFMI = -1;
        public Function? selectedFunction;
        public Coupling? selectedCoupling;
        public DataSet metadataDS
        {
            get => metadataService.MetadataDS;
            set => metadataService.MetadataDS = value;
        }
        public Dictionary<string, string> metaDataKeys
        {
            get => metadataService.MetaDataKeys;
            set => metadataService.MetaDataKeys = value;
        }
        public bool metaIsDirty
        {
            get => metadataService.MetaIsDirty;
            set => metadataService.MetaIsDirty = value;
        }
        //Done
        public string fnClass { get; set; } = "fn-hover";
        public List<string[]> dataRows { get; set; } = new List<string[]>();
        public Dictionary<string, string> dataKeys { get; set; } = new Dictionary<string, string>();
        public string selectedFn
        {
            get
            {
                return _selectedFn;
            }
            set
            {
                if (selectedFunction is not null)
                {
                    if (metaIsDirty)
                    {
                        updateMetadata(selectedFunction);
                    }
                    if (selectedFunction.groupIDNr.Value != "")
                    {
                        foreach (var fnG in functionList!.FindAll(x => x.groupIDNr.Value == selectedFunction.groupIDNr.Value))
                        {
                            fnG.groupType.Value = "";
                        }
                    }
                }
                _selectedFn = value;
                if (selectedMulti.Count > 0)
                {
                    foreach (var fnIDNr in selectedMulti)
                    {
                        var fn = functionList.Find(x => x.IDNr == fnIDNr);
                        if (fn is not null)
                        {
                            fn.dragFn = false;
                        }
                    }
                }
                selectedMulti = new List<string>();
                if (functionList is not null)
                {
                    selectedFunction = functionList.Find(x => x.IDNr == _selectedFn);
                }
                else
                {
                    selectedFunction = null;
                }
                if (_selectedFn != "-1" && selectedFunction is not null)
                {
                    selectedMulti.Add(value);
                    var parentIDNr = selectedFunction.groupIDNr.Value;
                    XmlNode? group = fnGroups!.SelectSingleNode($"Group[FunctionIDNr={_selectedFn}]");
                    if (group is not null)
                    {
                        selectedFunction.groupIDNr.Value = _selectedFn;
                        selectedFunction.group = group;
                        parentIDNr = _selectedFn;
                    }
                    else if (parentIDNr != "")
                    {
                        group = fnGroups!.SelectSingleNode($"Group[FunctionIDNr={parentIDNr}]");
                    }
                    if (parentIDNr != "" && group is not null)
                    {
                        if (group is not null)
                        {
                            functionList!.Find(x => x.IDNr == parentIDNr)!.groupType.Value = "parent";
                            foreach (var fnGID in group.SelectSingleNode("CHILD")!.InnerText.Split("|"))
                            {
                                var getFn = functionList.Find(x => x.IDNr == fnGID);
                                if (getFn is not null)
                                {
                                    if (!(getFn.groupActive.Value == "true" && getFn.groupIDNr.Value != "" && getFn.groupIDNr.Value != parentIDNr))
                                    {
                                        getFn.groupIDNr.Value = parentIDNr;
                                        getFn.groupType.Value = "group";
                                    }
                                }
                            }
                        }
                    }
                }
                else
                {
                    isDisabled = true;
                    fnName = "";
                }
                lastKey = "";
                showVariables = "";
            }
        }
        public string selectedLabel
        {
            get
            {
                return _selectedLabel;
            }
            set
            {
                _selectedLabel = value;
                if (couplingList is not null)
                {
                    selectedCoupling = couplingList.Find(x => x.Name == _selectedLabel);
                }
                else
                {
                    selectedCoupling = null;
                }
                if (_selectedLabel != "" && selectedCoupling is not null)
                {
                    selectedCoupling!.aspectClass = "fn-hover";
                }
            }
        }
        public bool AgentsLevelsViewActive
        {
            get => _agentsLevelsViewActive;
            set => _agentsLevelsViewActive = value;
        }
        public string touchAction { get; set; } = "auto";
        public int newFnStyle { get; set; } = 0;
        public int spreadsheetVisible { get; set; } = 0;
        public string aspectLabelsDisplay { get; set; } = "";
        public double tempZoomF { get; set; } = 1;
        public double tempZoomA { get; set; } = 1;
        public double scaleZoom { get; set; } = 1.5;
        public double canvasWidth { get; set; }
        public double canvasHeight { get; set; }
        public double viewWidth { get; set; } = 0;
        public double viewHeight { get; set; } = 0;
        public XmlDocument[] projectData_Undo
        {
            get => undoService.ProjectDataUndo;
            set => undoService.ProjectDataUndo = value;
        }
        public int undoLength => undoService.UndoLength;
        public XmlNode? fnGroups { get; set; }
        public string[] selectedFn_Undo
        {
            get => undoService.SelectedFnUndo;
            set => undoService.SelectedFnUndo = value;
        }
        public int undoIndex
        {
            get => undoService.UndoIndex;
            set => undoService.UndoIndex = value;
        }
        public List<Coupling> couplingList { get; set; } = new List<Coupling>();
        public List<Function> functionList { get; set; } = new List<Function>();
        public string fnName { get; set; } = "";
        public bool isDisabled { get; set; } = true;
        public List<Aspect> aspectsList { get; set; } = new List<Aspect>();
        public List<Aspect> outputsList { get; set; } = new List<Aspect>();
        public List<Agent> agentList { get; set; } = new List<Agent>();
        public List<Level> levelList { get; set; } = new List<Level>();
        public bool showModal { get; set; } = false;
        public bool showColorPicker { get; set; } = false;
        public bool showFMIPopup { get; set; } = false;
        public bool showPDFreport { get; set; } = false;
        public bool showFMIDisplaySetup { get; set; } = false;
        public string fmiMessage { get; set; } = "";
        public string fileName { get; set; } = "FMV_new.xfmv";
        private static readonly char[] InvalidProjectNameChars = Path.GetInvalidFileNameChars()
            .Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' })
            .Distinct()
            .ToArray();

        public static string NormalizeProjectFileName(string? rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return "FMV_new.xfmv";
            }
            var trimmed = rawName.Trim();
            if (trimmed.EndsWith(".xfmv", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 5).Trim();
            }
            var cleanedChars = trimmed
                .Select(ch => Array.IndexOf(InvalidProjectNameChars, ch) >= 0 ? '_' : ch)
                .ToArray();
            var cleaned = new string(cleanedChars).Trim().Trim('.');
            return string.IsNullOrWhiteSpace(cleaned) ? "FMV_new.xfmv" : $"{cleaned}.xfmv";
        }

        public void RenameProject(string? rawName)
        {
            fileName = NormalizeProjectFileName(rawName);
        }
        public bool fileLoaded { get; set; } = false;
        /// <summary>Set when a model was opened or the layout switched; the page fits it to the window after the next render.</summary>
        public bool fitPending { get; set; } = false;
        /// <summary>True after an edit since the model was opened or saved (shown as a dot next to the file name).</summary>
        public bool isDirty { get; set; } = false;
        /// <summary>Phones only: whether the editing panel is slid in over the canvas.</summary>
        public bool phonePanelOpen { get; set; } = false;
        public string inputDropStatus { get; set; } = "file-input-zone-drop";
        public string debugOutput { get; set; } = "";
        public bool isBackup { get; set; } = false;
        public int cycleDelay { get; set; } = 750;
        public string showVariables { get; set; } = "";
        // --- Script IDE / ST scripting state ---
        public bool scriptIDEVisible { get; set; } = false;
        public string scriptTargetFn { get; set; } = "-1";
        public List<FRAMLab.Shared.MainApp.Models.ScriptVariable> globalScriptVariables { get; set; } = new List<FRAMLab.Shared.MainApp.Models.ScriptVariable>();
        /// <summary>Scripting engine facade (set from Program.cs after construction to avoid a DI cycle).</summary>
        public FRAMLab.Shared.MainApp.Services.Scripting.ScriptingService? Scripting { get; set; }
        public void sFnScript(FRAMLab.Shared.MainApp.Models.ScriptModel script, string functionId)
        {
            updateUndo();
            projectDocumentService.SetFunctionScript(projectData_Undo[0], functionId, script);
        }
        /// <summary>Re-derive every function's aspect variables from the current coupling list,
        /// including the aspects the function declares in the model (orphan/unconnected ones).</summary>
        public void SyncScriptAspects()
        {
            var declaredByFunction = new Dictionary<string, List<FRAMLab.Shared.MainApp.Models.AspectVariable>>();
            void Collect(IEnumerable<Aspect> aspects, FRAMLab.Shared.MainApp.Models.AspectCategory category)
            {
                foreach (var a in aspects)
                {
                    if (!declaredByFunction.TryGetValue(a.FunctionIDNr, out var list))
                    {
                        list = new List<FRAMLab.Shared.MainApp.Models.AspectVariable>();
                        declaredByFunction[a.FunctionIDNr] = list;
                    }
                    list.Add(new FRAMLab.Shared.MainApp.Models.AspectVariable { Category = category, Label = a.IDName });
                }
            }
            Collect(aspectsList.Where(x => x.Type == "Input"), FRAMLab.Shared.MainApp.Models.AspectCategory.Input);
            Collect(aspectsList.Where(x => x.Type == "Precondition"), FRAMLab.Shared.MainApp.Models.AspectCategory.Precondition);
            Collect(aspectsList.Where(x => x.Type == "Resource"), FRAMLab.Shared.MainApp.Models.AspectCategory.Resource);
            Collect(aspectsList.Where(x => x.Type == "Control"), FRAMLab.Shared.MainApp.Models.AspectCategory.Control);
            Collect(aspectsList.Where(x => x.Type == "Time"), FRAMLab.Shared.MainApp.Models.AspectCategory.Time);
            Collect(outputsList, FRAMLab.Shared.MainApp.Models.AspectCategory.Output);

            foreach (var fn in functionList)
            {
                declaredByFunction.TryGetValue(fn.IDNr, out var declared);
                fn.Script.SyncAspects(couplingList, fn.IDNr, declared);
            }
        }
        /// <summary>Type-consistency warnings across all coupled functions (aspect type mismatches).</summary>
        public List<string> ScriptTypeMismatches()
        {
            return FRAMLab.Shared.MainApp.Models.AspectVariable.FindTypeMismatches(functionList, couplingList);
        }
        public double selectX { get; set; } = 0;
        public double selectY { get; set; } = 0;
        public double selectWidth { get; set; } = 0;
        public double selectHeight { get; set; } = 0;
        public List<string> selectedMulti { get; set; } = new List<string>();
        public bool isSelecting { get; set; } = false;
        public double startX { get; set; } = 0;
        public double startY { get; set; } = 0;
        public Dictionary<string, string> displaySetup => fmiDisplayConfigService.DisplaySetup;
        public Dictionary<string, double> displayValue => fmiDisplayConfigService.DisplayValue;
        public bool hideFMIhighlight { get; set; } = false;
        public bool hideFMIdisplaytext { get; set; } = false;
        public List<string> typeFMIdisplay 
        {
            get 
            {
                return fmiDisplayConfigService.TypeFMIDisplay;
            } 
            set
            {
                fmiDisplayConfigService.SetTypeFMIDisplay(projectData_Undo[0], value);
            }
        }
        public void defaultFnAttributes(XmlNode fn)
        {
            projectDocumentService.DefaultFnAttributes(projectData_Undo[0], fn);
        }
        public void defaultFnLabel()
        {
            projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={_selectedFn}]/IDName")!.InnerText = _selectedFn;
            selectedFunction!.IDName = _selectedFn;
            fnName = _selectedFn;
        }
        public void sFnIsInput(string isInput)
        {
            projectDocumentService.SetFunctionIsInput(projectData_Undo[0], _selectedFn, selectedFunction, isInput);
        }
        public void sFnOrphans(int orphans)
        {
            projectDocumentService.SetFunctionOrphans(projectData_Undo[0], _selectedFn, selectedFunction, orphans);
        }
        public void sFnFunctionType()
        {
            projectDocumentService.SetFunctionTypeByConnections(projectData_Undo[0], selectedFn, selectedFunction);
        }
        public void setFunctionType(string functionId, string functionType, Function? function = null)
        {
            projectDocumentService.SetFunctionType(projectData_Undo[0], functionId, functionType, function);
        }
        public void deleteFn()
        {
            if (projectDocumentService.DeleteFunction(this))
            {
                _selectedFn = "-1";
            }
        }
        public void sFnIDName(string IDName)
        {
            projectDocumentService.SetFunctionIdName(this, IDName);
        }
        public void sFnDesc(string FnDesc)
        {
            projectDocumentService.SetFunctionDescription(this, FnDesc);
        }
        public void updateFnXY(double x, double y, string? sFn = null)
        {
            projectDocumentService.UpdateFunctionXY(projectData_Undo[0], _selectedFn, x, y, sFn);
        }
        public void ToggleAgentsLevelsView()
        {
            if (_agentsLevelsViewActive)
            {
                agentLevelService.RestoreAgentsLevelsView();
            }
            else
            {
                agentLevelService.ApplyAgentsLevelsView();
            }
        }
        public void updateAspectXY(double x, double y, string directionX, string directionY)
        {
            projectDocumentService.UpdateAspectXY(projectData_Undo[0], selectedLabel, x, y, directionX, directionY);
        }
        public void updateDisplaySetup(string index, string attr, string value)
        {
            fmiDisplayConfigService.UpdateDisplaySetup(projectData_Undo[0], index, attr, value);
        }
        public void checkDisplayValues(string index)
        {
            fmiDisplayConfigService.CheckDisplayValues(index);
        }
        public void initialDisplaySetup(string attr, string value, bool overwrite = false)
        {
            fmiDisplayConfigService.InitialDisplaySetup(projectData_Undo[0], attr, value, overwrite);
        }
        public void updateKvalue(Function fn, string attr, string value)
        {
            if (projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={fn.IDNr}]/@{attr}") == null)
            {
                projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={fn.IDNr}]")!.Attributes!.Append(projectData_Undo[0].CreateAttribute(attr));
            }
            projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={fn.IDNr}]/@{attr}")!.Value = value;
            double tryValue = double.NaN;
            double.TryParse(value, CultureInfo.InvariantCulture, out tryValue);
            fn.Kvalues[attr] = tryValue;
        }
        public void updateColor(string selectedColor)
        {
            updateUndo();
            var setStyle = "custom";
            if (selectedColor == "")
            {
                setStyle = "";
            }
            else
            {
                selectedColor = uint.Parse(selectedColor.Replace("#", ""), NumberStyles.HexNumber).ToString();
            }
            foreach (var ID in selectedMulti)
            {
                if (projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={ID}]/@style") == null)
                {
                    XmlAttribute fnColorStyle = projectData_Undo[0].CreateAttribute("style");
                    projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={ID}]")!.Attributes!.Append(fnColorStyle);
                }
                if (projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={ID}]/@color") == null)
                {
                    XmlAttribute fnColorValue = projectData_Undo[0].CreateAttribute("color");
                    projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={ID}]")!.Attributes!.Append(fnColorValue);
                }
                projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={ID}]/@style")!.InnerText = setStyle;
                var setFn = functionList.Find(x => x.IDNr == ID);
                setFn!.fnColorStyle = setStyle;
                projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={ID}]/@color")!.InnerText = selectedColor;
                setFn!.fnColorValue = selectedColor;
            }
        }
        public void updateUndo()
        {
            isDirty = true;
            undoService.UpdateUndo(_selectedFn);
        }
        public void reSetAspect(string[] dictArray, double xO, double yO, double aX, double aY, int aFW)
        {
            projectDocumentService.ResetAspect(this, dictArray, xO, yO, aX, aY, aFW);
        }
        public void CreateMetadataTable(XmlNode fn)
        {
            metadataService.CreateMetadataTable(fn);
        }
        public void updateMetadata (Function sFn)
        {
            metadataService.UpdateMetadata(projectData_Undo[0], sFn);
        }
        public void beginMultiSelect()
        {
            isSelecting = false;
            if (_selectedFn != "-1" && selectedFunction?.IDName == "")
            {
                defaultFnLabel();
            }
            if (selectedCoupling is not null)
            {
                selectedCoupling.aspectClass = "fn-point";
            }
            selectedFn = "-1";
            selectedLabel = "";
            touchAction = "auto";
        }
        public void groupFunctions()
        {
            if (selectedMulti.Count > 0)
            {
                foreach (var ID in selectedMulti)
                {

                }
            }
        }
        public void addMetadataResults(Function fnBG)
        {
            metadataService.AddMetadataResults(fnBG, cycleFMI);
        }
        public void calcVariables(Function iBG)
        {
            metadataService.CalcVariables(iBG, couplingList, functionList, cycleFMI);
        }
        public string eval(string str, Dictionary<string, string[]> variables)
        {
            return fmiInterpreter.EvaluateExpression(str, variables, buildFmiContext(), selectedFunction?.IDNr ?? "");
        }
        // ── FMI runtime ─────────────────────────────────────────
        public FmiRunState fmiRunState => fmiInterpreter.RunState;
        public FmiModelDefinition fmiDefinition => fmiInterpreter.Definition;
        private FmiEvaluationContext buildFmiContext()
        {
            return new FmiEvaluationContext
            {
                FunctionList = functionList,
                CouplingList = couplingList,
                Cycle = cycleFMI,
                DataRows = dataRows,
                DataKeys = dataKeys
            };
        }
        public void initFmiRuntime()
        {
            fmiInterpreter.Initialize(fmiDefinitionService.MergeWithImplicit(fmiDefinitionService.Load(projectData_Undo[0]), functionList), functionList);
            fmiData?.Configure(fmiInterpreter.Definition.DataSources, fmiInterpreter.Definition.DataUses);
            foreach (var diagnostic in fmiInterpreter.Definition.LoadDiagnostics)
            {
                Console.WriteLine($"FMI {diagnostic.Severity}: {diagnostic.Source}: {diagnostic.Message}");
            }
        }
        public void fmiFunctionAdded(Function fn)
        {
            fmiInterpreter.OnFunctionAdded(fn);
        }
        /// <summary>Structured FMI run log (the log panel); <see cref="fmiMessage"/> keeps the plain text for saving.</summary>
        public List<FmiLogEntry> fmiLog { get; } = new();
        /// <summary>Unknown variables from the last cycle that are waiting for the user's decision.</summary>
        public List<FmiUnknownVariable> fmiUnknownVariables { get; set; } = new();
        public bool showFMIUnknownVariables { get; set; } = false;
        /// <summary>FMI Setup dialog (typed variables and macros).</summary>
        public bool showFMISetup { get; set; } = false;

        /// <summary>Append one entry to the run log (plain text and structured).</summary>
        public void appendFmiLog(string text, FmiLogLevel level = FmiLogLevel.Info, string origin = "Run", Function? fn = null)
        {
            fmiMessage += text;
            var message = text.Trim('\n');
            if (message.Length > 0)
            {
                fmiLog.Add(new FmiLogEntry(cycleFMI, level, origin, fn?.IDNr ?? "", fn?.IDName ?? "", message));
            }
        }
        public void clearFmiLog()
        {
            fmiMessage = "";
            fmiLog.Clear();
            fmiLogQueue.Clear();
        }

        /// <summary>Diagnostics waiting to be written to the FMI log by the run.</summary>
        private readonly List<FmiDiagnostic> fmiLogQueue = new();
        private void queueFmiDiagnostics(IEnumerable<FmiDiagnostic> diagnostics)
        {
            foreach (var diagnostic in diagnostics)
            {
                Console.WriteLine($"FMI {diagnostic.Severity}: {diagnostic.Source}: {diagnostic.Message}");
                fmiLogQueue.Add(diagnostic);
            }
        }
        private void drainPendingDiagnostics()
        {
            if (fmiInterpreter is FmiInterpreter interpreter && interpreter.PendingDiagnostics.Count > 0)
            {
                queueFmiDiagnostics(interpreter.PendingDiagnostics);
                interpreter.PendingDiagnostics.Clear();
            }
        }
        private static readonly System.Text.RegularExpressions.Regex diagnosticFunctionPattern = new(@"^Fn (\S+) / key ");
        private void logFmiDiagnostic(FmiDiagnostic d)
        {
            var level = d.Severity switch
            {
                FmiDiagnosticSeverity.Error => FmiLogLevel.Error,
                FmiDiagnosticSeverity.Warning => FmiLogLevel.Warning,
                _ => FmiLogLevel.Info,
            };
            var origin = d.Source.StartsWith("macro") ? "Macro" : d.Source.StartsWith("Fn ") ? "Equation" : "Model";
            var match = diagnosticFunctionPattern.Match(d.Source);
            var fn = match.Success ? functionList.Find(f => f.IDNr == match.Groups[1].Value) : null;
            appendFmiLog($"{d.Severity.ToString().ToUpperInvariant()}: {d.Source}: {d.Message}\n", level, origin, fn);
        }
        /// <summary>Append queued diagnostics to the FMI log. With includeLoad (run start) the
        /// definition-load diagnostics are written first, so every run's log shows them.</summary>
        public void flushFmiDiagnostics(bool includeLoad = false)
        {
            if (includeLoad)
            {
                foreach (var diagnostic in fmiInterpreter.Definition.LoadDiagnostics)
                {
                    logFmiDiagnostic(diagnostic);
                }
            }
            foreach (var diagnostic in fmiLogQueue)
            {
                logFmiDiagnostic(diagnostic);
            }
            fmiLogQueue.Clear();
        }
        /// <summary>Equations may read last cycle's values as Prev_Key (FMI panel toggle).</summary>
        public bool fmiPrevVariables
        {
            get => fmiInterpreter is FmiInterpreter interpreter && interpreter.EnablePrevVariables;
            set { if (fmiInterpreter is FmiInterpreter interpreter) interpreter.EnablePrevVariables = value; }
        }
        /// <summary>The user chose to read this unknown variable as 0 (until the model is reloaded).</summary>
        public void acceptFmiUnknownVariable(FmiUnknownVariable unknown)
        {
            if (fmiInterpreter is FmiInterpreter interpreter)
            {
                interpreter.AcceptedUnknownVariables.Add(unknown.AcceptKey);
            }
        }
        /// <summary>Add a metadata key (with an initial value) to a function and persist it to the XML.
        /// Returns false when the name is not a valid key or the function already has it.</summary>
        public bool addMetadataKey(Function fn, string key, string value)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^[A-Z][A-Za-z0-9_]*$") || fn.metadata.Any(m => m[0] == key))
            {
                return false;
            }
            updateUndo();
            fn.metadata.Add(new string[] { key, value, "", "", value });
            if (!metaDataKeys.ContainsKey(key))
            {
                metaDataKeys.Add(key, "");
            }
            var cols = metadataDS.Tables["Metadata"]?.Columns;
            if (cols is not null && !cols.Contains(key))
            {
                cols.Add(new DataColumn(key, typeof(string)));
                cols.Add(new DataColumn($"{key}-active", typeof(string)));
                cols.Add(new DataColumn($"{key}-equation", typeof(string)));
            }
            updateMetadata(fn);
            return true;
        }
        /// <summary>Which functions use scripts / macros, and how many declared variables and globals exist.</summary>
        public FmiModelUsage fmiUsage() => FmiModelUsage.Analyze(functionList, fmiDefinition, globalScriptVariables.Count);
        /// <summary>Live data sources for api("source", "path"); set from Program.cs.</summary>
        public FmiDataService? fmiData { get; set; }
        /// <summary>The FMI run loop, created on first use (survives the FMI panel being re-rendered).</summary>
        public FmiRunEngine? fmiRun { get; set; }
        public void fmiBeginCycle()
        {
            fmiInterpreter.BeginCycle(buildFmiContext());
            drainPendingDiagnostics();
        }
        public FmiEvaluationResult fmiEvaluate(Function fn)
        {
            var result = fmiInterpreter.EvaluateFunction(fn, buildFmiContext());
            queueFmiDiagnostics(result.Diagnostics);
            drainPendingDiagnostics(); // macro expansion reports through PendingDiagnostics
            return result;
        }
        public void fmiEndCycle()
        {
            fmiInterpreter.EndCycle(buildFmiContext());
        }
        public void fmiReset()
        {
            fmiInterpreter.Reset(functionList);
            fmiData?.Reset();
        }
        public XmlNode EnsureFmiRoot()
        {
            return fmiDefinitionService.EnsureFmiRoot(projectData_Undo[0]);
        }
        public void UpsertFmiVariable(FmiVariableDefinition def)
        {
            updateUndo();
            fmiDefinitionService.UpsertVariable(projectData_Undo[0], def);
            initFmiRuntime();
        }
        public void RemoveFmiVariable(string name, string functionId)
        {
            updateUndo();
            fmiDefinitionService.RemoveVariable(projectData_Undo[0], name, functionId);
            initFmiRuntime();
        }
        public bool UpsertFmiMacro(FmiMacroDefinition macro)
        {
            updateUndo();
            if (!fmiDefinitionService.UpsertMacro(projectData_Undo[0], macro))
            {
                return false;
            }
            initFmiRuntime();
            return true;
        }
        public bool RemoveFmiMacro(string name, string functionId)
        {
            updateUndo();
            if (!fmiDefinitionService.RemoveMacro(projectData_Undo[0], name, functionId))
            {
                return false;
            }
            initFmiRuntime();
            return true;
        }
        public void UpsertFmiDataSource(FmiDataSource source, string? previousName = null)
        {
            updateUndo();
            if (previousName is not null && previousName != source.Name)
            {
                fmiDefinitionService.RemoveDataSource(projectData_Undo[0], previousName);
            }
            fmiDefinitionService.UpsertDataSource(projectData_Undo[0], source);
            initFmiRuntime();
        }
        public void RemoveFmiDataSource(string name)
        {
            updateUndo();
            fmiDefinitionService.RemoveDataSource(projectData_Undo[0], name);
            initFmiRuntime();
        }
        public void SetFmiDataTiming(string source, string functionId, FmiDataTiming timing)
        {
            updateUndo();
            // reading on activation is the default, so it needs no entry in the file
            fmiDefinitionService.SetDataTiming(projectData_Undo[0], source, functionId,
                timing == FmiDataTiming.OnActivation ? null : timing);
            initFmiRuntime();
        }
        // ── Agents ──────────────────────────────────────────────
        public XmlNode EnsureAgentsRoot()
        {
            if (projectData_Undo[0].SelectSingleNode("//FM/Agents") is not XmlNode root)
            {
                root = projectData_Undo[0].CreateElement("Agents");
                projectData_Undo[0].SelectSingleNode("//FM")!.AppendChild(root);
            }
            return root;
        }

        public Agent CreateAgent(string name, string agentType = "", string color = "")
        {
            updateUndo();
            var agentsRoot = EnsureAgentsRoot();
            int nextId = NextId("//FM/Agents/Agent/IDNr");
            var node = projectData_Undo[0].CreateElement("Agent");
            AppendChildElement(node, "IDNr", nextId.ToString());
            AppendChildElement(node, "Name", name);
            AppendChildElement(node, "AgentType", agentType);
            AppendChildElement(node, "Color", color);
            agentsRoot.AppendChild(node);
            var agent = new Agent(node);
            agentList.Add(agent);
            agentLevelService.RefreshAgentsLevelsLayout();
            return agent;
        }

        public void RenameAgent(Agent agent, string newName)
        {
            var trimmed = newName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(trimmed) || agent.Name == trimmed) return;
            updateUndo();
            agent.Name = trimmed;
            var node = projectData_Undo[0]?.SelectSingleNode($"//FM/Agents/Agent[IDNr=\"{agent.IDNr}\"]");
            if (node is not null)
            {
                var nameNode = node.SelectSingleNode("Name");
                if (nameNode is null)
                {
                    AppendChildElement(node, "Name", trimmed);
                }
                else
                {
                    nameNode.InnerText = trimmed;
                }
            }
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void ReorderAgents(string sourceAgentId, string targetAgentId)
        {
            if (string.IsNullOrWhiteSpace(sourceAgentId) || string.IsNullOrWhiteSpace(targetAgentId) || sourceAgentId == targetAgentId)
            {
                return;
            }
            var sourceIndex = agentList.FindIndex(a => a.IDNr == sourceAgentId);
            var targetIndex = agentList.FindIndex(a => a.IDNr == targetAgentId);
            if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return;

            updateUndo();
            var moved = agentList[sourceIndex];
            agentList.RemoveAt(sourceIndex);
            agentList.Insert(targetIndex, moved);
            SyncAgentOrderToXml();
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        private void SyncAgentOrderToXml()
        {
            var agentsRoot = projectData_Undo[0]?.SelectSingleNode("//FM/Agents");
            if (agentsRoot is null) return;
            var nodesById = new Dictionary<string, XmlNode>();
            foreach (XmlNode child in agentsRoot.SelectNodes("Agent")!)
            {
                var id = child.SelectSingleNode("IDNr")?.InnerText ?? "";
                if (!string.IsNullOrEmpty(id)) nodesById[id] = child;
            }
            foreach (var agent in agentList)
            {
                if (nodesById.TryGetValue(agent.IDNr, out var node))
                {
                    agentsRoot.AppendChild(node);
                }
            }
        }

        public void UpdateAgentColor(Agent agent, string color)
        {
            updateUndo();
            agent.Color = color;
            var node = projectData_Undo[0].SelectSingleNode($"//FM/Agents/Agent[IDNr=\"{agent.IDNr}\"]");
            if (node is not null)
            {
                var colorNode = node.SelectSingleNode("Color");
                if (colorNode is null)
                {
                    AppendChildElement(node, "Color", color);
                }
                else
                {
                    colorNode.InnerText = color;
                }
            }
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void RemoveAgent(string agentId)
        {
            updateUndo();
            var node = projectData_Undo[0].SelectSingleNode($"//FM/Agents/Agent[IDNr=\"{agentId}\"]");
            node?.ParentNode?.RemoveChild(node);
            agentList.RemoveAll(a => a.IDNr == agentId);
            // clear from any assigned functions
            foreach (var fn in functionList.Where(f => f.AgentId == agentId))
            {
                fn.AgentId = "";
                SyncFunctionAttribute(fn, "agentId", "");
            }
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void AssignAgentToFunction(Function function, string agentId)
        {
            updateUndo();
            function.AgentId = agentId;
            SyncFunctionAttribute(function, "agentId", agentId);
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void ClearAgentFromFunction(Function function)
        {
            updateUndo();
            function.AgentId = "";
            SyncFunctionAttribute(function, "agentId", "");
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        // ── Levels ─────────────────────────────────────────────
        public XmlNode EnsureLevelsRoot()
        {
            if (projectData_Undo[0].SelectSingleNode("//FM/Levels") is not XmlNode root)
            {
                root = projectData_Undo[0].CreateElement("Levels");
                projectData_Undo[0].SelectSingleNode("//FM")!.AppendChild(root);
            }
            return root;
        }

        public List<Level> GetOrderedLevels()
        {
            return levelList
                .Select((level, index) => (level, index))
                .OrderBy(item => item.level.Hierarchy)
                .ThenBy(item => item.index)
                .Select(item => item.level)
                .ToList();
        }

        public Level CreateLevel(string name, int hierarchy = 0, string color = "")
        {
            updateUndo();
            var levelsRoot = EnsureLevelsRoot();
            int nextId = NextId("//FM/Levels/Level/IDNr");
            var node = projectData_Undo[0].CreateElement("Level");
            if (!string.IsNullOrWhiteSpace(color))
            {
                var colorAttribute = projectData_Undo[0].CreateAttribute("color");
                colorAttribute.Value = color;
                node.Attributes!.Append(colorAttribute);
            }
            AppendChildElement(node, "IDNr", nextId.ToString());
            AppendChildElement(node, "Name", name);
            AppendChildElement(node, "Hierarchy", hierarchy.ToString());
            levelsRoot.AppendChild(node);
            var level = new Level(node);
            levelList.Add(level);
            agentLevelService.RefreshAgentsLevelsLayout();
            return level;
        }

        public void RenameLevel(Level level, string newName)
        {
            var trimmed = newName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(trimmed) || level.Name == trimmed) return;
            updateUndo();
            level.Name = trimmed;
            var node = projectData_Undo[0]?.SelectSingleNode($"//FM/Levels/Level[IDNr=\"{level.IDNr}\"]");
            if (node is not null)
            {
                var nameNode = node.SelectSingleNode("Name");
                if (nameNode is null)
                {
                    AppendChildElement(node, "Name", trimmed);
                }
                else
                {
                    nameNode.InnerText = trimmed;
                }
            }
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void ReorderLevels(string sourceLevelId, string targetLevelId)
        {
            if (string.IsNullOrWhiteSpace(sourceLevelId) || string.IsNullOrWhiteSpace(targetLevelId) || sourceLevelId == targetLevelId)
            {
                return;
            }
            var ordered = GetOrderedLevels();
            var sourceIndex = ordered.FindIndex(l => l.IDNr == sourceLevelId);
            var targetIndex = ordered.FindIndex(l => l.IDNr == targetLevelId);
            if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return;

            updateUndo();
            var moved = ordered[sourceIndex];
            ordered.RemoveAt(sourceIndex);
            ordered.Insert(targetIndex, moved);

            for (var i = 0; i < ordered.Count; i++)
            {
                ordered[i].Hierarchy = i;
            }
            levelList = ordered;
            SyncLevelOrderToXml();
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        private void SyncLevelOrderToXml()
        {
            var levelsRoot = projectData_Undo[0]?.SelectSingleNode("//FM/Levels");
            if (levelsRoot is null) return;
            var nodesById = new Dictionary<string, XmlNode>();
            foreach (XmlNode child in levelsRoot.SelectNodes("Level")!)
            {
                var id = child.SelectSingleNode("IDNr")?.InnerText ?? "";
                if (!string.IsNullOrEmpty(id)) nodesById[id] = child;
            }
            foreach (var level in levelList)
            {
                if (!nodesById.TryGetValue(level.IDNr, out var node)) continue;
                var hierarchyNode = node.SelectSingleNode("Hierarchy");
                if (hierarchyNode is null)
                {
                    AppendChildElement(node, "Hierarchy", level.Hierarchy.ToString());
                }
                else
                {
                    hierarchyNode.InnerText = level.Hierarchy.ToString();
                }
                levelsRoot.AppendChild(node);
            }
        }

        public void UpdateLevelColor(Level level, string color)
        {
            updateUndo();
            level.Color = color;
            var node = projectData_Undo[0].SelectSingleNode($"//FM/Levels/Level[IDNr=\"{level.IDNr}\"]");
            if (node is not null)
            {
                var colorAttribute = node.Attributes?["color"];
                if (colorAttribute is null)
                {
                    colorAttribute = projectData_Undo[0].CreateAttribute("color");
                    node.Attributes!.Append(colorAttribute);
                }
                colorAttribute.Value = color;
            }
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void RemoveLevel(string levelId)
        {
            updateUndo();
            var node = projectData_Undo[0].SelectSingleNode($"//FM/Levels/Level[IDNr=\"{levelId}\"]");
            node?.ParentNode?.RemoveChild(node);
            levelList.RemoveAll(l => l.IDNr == levelId);
            foreach (var fn in functionList.Where(f => f.LevelId == levelId))
            {
                fn.LevelId = "";
                SyncFunctionAttribute(fn, "levelId", "");
            }
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void AssignLevelToFunction(Function function, string levelId)
        {
            updateUndo();
            function.LevelId = levelId;
            SyncFunctionAttribute(function, "levelId", levelId);
            agentLevelService.RefreshAgentsLevelsLayout();
        }

        public void ClearLevelFromFunction(Function function)
        {
            updateUndo();
            function.LevelId = "";
            SyncFunctionAttribute(function, "levelId", "");
            agentLevelService.RefreshAgentsLevelsLayout();
        }


        

        // ── Shared XML helpers ─────────────────────────────────
        private void SyncFunctionAttribute(Function function, string attrName, string value)
        {
            var fnNode = projectData_Undo[0].SelectSingleNode($"//FM/Functions/Function[IDNr={function.IDNr}]");
            if (fnNode is null) return;
            if (fnNode.Attributes![attrName] is null)
            {
                fnNode.Attributes.Append(projectData_Undo[0].CreateAttribute(attrName));
            }
            fnNode.Attributes[attrName]!.Value = value;
        }

        private int NextId(string xpath)
        {
            int next = 0;
            var nodes = projectData_Undo[0].SelectNodes(xpath);
            if (nodes is not null)
            {
                foreach (XmlNode n in nodes)
                {
                    if (int.TryParse(n.InnerText, out var v))
                        next = Math.Max(next, v + 1);
                }
            }
            return next;
        }

        private void AppendChildElement(XmlNode parent, string name, string value)
        {
            var el = projectData_Undo[0].CreateElement(name);
            el.InnerText = value;
            parent.AppendChild(el);
        }
    }
}
