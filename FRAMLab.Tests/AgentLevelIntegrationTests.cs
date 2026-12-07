using System.Xml;
using FRAMLab.Shared;
using FRAMLab.Shared.MainApp.Models;
using FRAMLab.Shared.MainApp.Services;
using FRAMLab.Shared.MainApp.Services.Scripting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FRAMLab.Tests;

public class AgentLevelIntegrationTests
{
    private static (StateContainer state, AgentLevelService service) CreateStateWithModel()
    {
        var config = new ConfigurationBuilder().Build();
        var agentLevelService = new AgentLevelService(config);
        var expressionEvaluator = new ExpressionEvaluator();
        var metadataService = new MetadataService();
        var fmiInterpreter = new FmiInterpreter(expressionEvaluator, metadataService);
        var state = new StateContainer(
            new FMIDisplayConfigService(),
            metadataService,
            new UndoService(),
            new ProjectDocumentService(),
            new FmiDefinitionService(),
            fmiInterpreter,
            agentLevelService);

        var doc = new XmlDocument();
        doc.LoadXml(
            "<FM Version=\"0,3,0,0\">" +
            "<Functions>" +
            "<Function fnStyle=\"0\" orphans=\"0\" x=\"10\" y=\"20\" agentId=\"0\" levelId=\"0\"><IDNr>0</IDNr><FunctionType>0</FunctionType><IDName>Forecast</IDName></Function>" +
            "<Function fnStyle=\"0\" orphans=\"0\" x=\"120\" y=\"20\" agentId=\"1\" levelId=\"1\"><IDNr>1</IDNr><FunctionType>0</FunctionType><IDName>Dispatch</IDName></Function>" +
            "</Functions>" +
            "<Aspects />" +
            "<Agents>" +
            "<Agent><IDNr>0</IDNr><Name>Zulu Team</Name><AgentType>Human</AgentType><Color>#E07A1F</Color></Agent>" +
            "<Agent><IDNr>1</IDNr><Name>Alpha Sensor</Name><AgentType>Technological</AgentType><Color>#3A7BD5</Color></Agent>" +
            "</Agents>" +
            "<Levels>" +
            "<Level color=\"#E8DAEF\"><IDNr>0</IDNr><Name>Strategic</Name><Hierarchy>0</Hierarchy></Level>" +
            "<Level color=\"#D5F5E3\"><IDNr>1</IDNr><Name>Operational</Name><Hierarchy>1</Hierarchy></Level>" +
            "</Levels>" +
            "</FM>");

        state.projectData_Undo[0] = doc;
        state.fileLoaded = true;
        foreach (XmlNode fnNode in doc.SelectNodes("//FM/Functions/Function")!)
            state.functionList.Add(new Function(fnNode));
        foreach (XmlNode aNode in doc.SelectNodes("//FM/Agents/Agent")!)
            state.agentList.Add(new Agent(aNode));
        foreach (XmlNode lNode in doc.SelectNodes("//FM/Levels/Level")!)
            state.levelList.Add(new Level(lNode));

        return (state, agentLevelService);
    }

    [Theory]
    [InlineData("Winter Gritting", "Winter Gritting.xfmv")]
    [InlineData("Winter Gritting.xfmv", "Winter Gritting.xfmv")]
    [InlineData("  My:Model/v2?  ", "My_Model_v2_.xfmv")]
    [InlineData("", "FMV_new.xfmv")]
    [InlineData("   ", "FMV_new.xfmv")]
    public void NormalizeProjectFileName_HandlesExtensionsWhitespaceAndInvalidChars(string input, string expected)
    {
        Assert.Equal(expected, StateContainer.NormalizeProjectFileName(input));
    }

    [Fact]
    public void AgentsLevelsView_UsesLevelAsInfillAndAgentAsEdgeColor_AndPreservesCustomOrder()
    {
        var (state, service) = CreateStateWithModel();

        state.ToggleAgentsLevelsView();

        // Columns must follow agentList order (Zulu Team before Alpha Sensor), not alphabetical order.
        Assert.Equal(new[] { "0", "1" }, service.TableColumns.Select(c => c.AgentId).ToArray());
        Assert.Equal(new[] { "#E07A1F", "#3A7BD5" }, service.TableColumns.Select(c => c.StrokeColor).ToArray());

        // Rows follow level hierarchy order.
        Assert.Equal(new[] { "0", "1" }, service.TableRows.Select(r => r.LevelId).ToArray());
        Assert.Equal(new[] { "#E8DAEF", "#D5F5E3" }, service.TableRows.Select(r => r.FillColor).ToArray());

        // Each cell combines its row's Level color (infill) and its column's Agent color (edge/stroke).
        var cell00 = service.TableCells.Single(c => c.LevelId == "0" && c.AgentId == "0");
        Assert.Equal("#E8DAEF", cell00.FillColor);
        Assert.Equal("#E07A1F", cell00.StrokeColor);
        Assert.True(cell00.HasLevelColor);
        Assert.True(cell00.HasAgentColor);

        var cell11 = service.TableCells.Single(c => c.LevelId == "1" && c.AgentId == "1");
        Assert.Equal("#D5F5E3", cell11.FillColor);
        Assert.Equal("#3A7BD5", cell11.StrokeColor);

        // Updating an agent's color refreshes the active view's cell strokes immediately.
        state.UpdateAgentColor(state.agentList[0], "#112233");
        Assert.Equal("#112233", service.TableCells.Single(c => c.LevelId == "0" && c.AgentId == "0").StrokeColor);
    }

    [Fact]
    public void RenameAndReorderAgentsAndLevels_PersistsToXmlAndUpdatesTableView()
    {
        var (state, service) = CreateStateWithModel();
        state.ToggleAgentsLevelsView();

        state.RenameAgent(state.agentList[0], "Duty Crew");
        state.RenameLevel(state.levelList[1], "Field Ops");

        Assert.Equal("Duty Crew", state.projectData_Undo[0].SelectSingleNode("//FM/Agents/Agent[IDNr=\"0\"]/Name")!.InnerText);
        Assert.Equal("Field Ops", state.projectData_Undo[0].SelectSingleNode("//FM/Levels/Level[IDNr=\"1\"]/Name")!.InnerText);
        Assert.Equal("Duty Crew", service.TableColumns[0].AgentName);
        Assert.Equal("Field Ops", service.TableRows[1].LevelName);

        // Drag-and-drop reorder: move Agent 1 ahead of Agent 0, and Level 1 ahead of Level 0.
        state.ReorderAgents("1", "0");
        state.ReorderLevels("1", "0");

        Assert.Equal(new[] { "1", "0" }, state.agentList.Select(a => a.IDNr).ToArray());
        Assert.Equal(new[] { "1", "0" }, service.TableColumns.Select(c => c.AgentId).ToArray());
        Assert.Equal(new[] { "1", "0" }, state.projectData_Undo[0].SelectNodes("//FM/Agents/Agent/IDNr")!.Cast<XmlNode>().Select(n => n.InnerText).ToArray());

        Assert.Equal(new[] { "1", "0" }, state.levelList.Select(l => l.IDNr).ToArray());
        Assert.Equal(new[] { 0, 1 }, state.levelList.Select(l => l.Hierarchy).ToArray());
        Assert.Equal(new[] { "1", "0" }, service.TableRows.Select(r => r.LevelId).ToArray());
        Assert.Equal(new[] { "1", "0" }, state.projectData_Undo[0].SelectNodes("//FM/Levels/Level/IDNr")!.Cast<XmlNode>().Select(n => n.InnerText).ToArray());
        Assert.Equal("0", state.projectData_Undo[0].SelectSingleNode("//FM/Levels/Level[IDNr=\"1\"]/Hierarchy")!.InnerText);
        Assert.Equal("1", state.projectData_Undo[0].SelectSingleNode("//FM/Levels/Level[IDNr=\"0\"]/Hierarchy")!.InnerText);
    }

    [Fact]
    public void StScript_CanCallAgentAndLevelHostFunctionsAndBuiltins()
    {
        var agents = new List<Agent> { new("3", "Duty manager", "Human") { Color = "#E07A1F" } };
        var levels = new List<Level> { new("1", "Tactical", hierarchy: 1) { Color = "#FCF3CF" } };

        var scripting = new ScriptingService(NullLogger<ScriptingService>.Instance)
        {
            AgentsProvider = () => agents,
            LevelsProvider = () => levels,
        };

        var doc = new XmlDocument();
        doc.LoadXml("<FM><Function fnStyle=\"0\" orphans=\"0\" x=\"0\" y=\"0\" agentId=\"3\" levelId=\"1\"><IDNr>5</IDNr><FunctionType>0</FunctionType><IDName>Decide</IDName></Function></FM>");
        var fn = new Function(doc.SelectSingleNode("//Function")!);
        fn.Script.Source =
            "IF GetAgent() = 'Duty manager' AND AgentType = 'Human' AND GetLevel() = 'Tactical' AND LevelHierarchy = 1 THEN " +
            "  SetOutput('Summary', Agent + '|' + GetAgentId() + '|' + Level + '|' + GetLevelId() + '|' + GetLevelHierarchy()); " +
            "END_IF;";

        var compiled = scripting.Compile(fn);
        Assert.False(compiled.HasErrors, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));

        var ctx = scripting.ExecuteCycle(fn, 1);
        Assert.NotNull(ctx);
        Assert.Empty(ctx!.RuntimeIssues);
        Assert.Equal("Duty manager|3|Tactical|1|1", Function.VariableText(fn.getVariable("Summary")!));

        // TestRun should resolve the same Agent/Level values too.
        var testRun = scripting.TestRun(fn, 1, new Dictionary<string, string>(), new Dictionary<string, string>());
        Assert.False(testRun.HasErrors, string.Join("; ", testRun.Issues.Select(i => i.Message)));
        Assert.Equal("Duty manager|3|Tactical|1|1", testRun.Outputs["Summary"]);
    }

    [Fact]
    public void StScript_UnassignedAgentAndLevelReturnSafeDefaults_AndBuiltinsAreReadOnly()
    {
        var scripting = new ScriptingService(NullLogger<ScriptingService>.Instance)
        {
            AgentsProvider = () => Array.Empty<Agent>(),
            LevelsProvider = () => Array.Empty<Level>(),
        };

        var doc = new XmlDocument();
        doc.LoadXml("<FM><Function fnStyle=\"0\" orphans=\"0\" x=\"0\" y=\"0\"><IDNr>6</IDNr><FunctionType>0</FunctionType><IDName>Unassigned</IDName></Function></FM>");
        var fn = new Function(doc.SelectSingleNode("//Function")!);
        fn.Script.Source = "SetOutput('Res', GetAgent() + ':' + GetLevel() + ':' + GetLevelHierarchy());";

        var ctx = scripting.ExecuteCycle(fn, 0);
        Assert.NotNull(ctx);
        Assert.Empty(ctx!.RuntimeIssues);
        Assert.Equal("::-1", Function.VariableText(fn.getVariable("Res")!));

        // Assigning to built-in Agent or Level without declaring a variable should be a compile error.
        fn.Script.Source = "Agent := 'Other';";
        var bad = scripting.Compile(fn);
        Assert.True(bad.HasErrors);
    }

    [Fact]
    public void ScriptCompletions_IncludesAgentAndLevelHostFunctionsAndBuiltins()
    {
        var scripting = new ScriptingService(NullLogger<ScriptingService>.Instance);
        var doc = new XmlDocument();
        doc.LoadXml("<FM><Function fnStyle=\"0\" orphans=\"0\" x=\"0\" y=\"0\"><IDNr>1</IDNr><FunctionType>0</FunctionType><IDName>F</IDName></Function></FM>");
        var fn = new Function(doc.SelectSingleNode("//Function")!);

        var items = ScriptCompletions.Build(scripting.BuildSymbols(fn)).ToDictionary(i => i.Label);

        Assert.Equal("STRING (read-only)", items["Agent"].Detail);
        Assert.Equal("STRING (read-only)", items["Level"].Detail);
        Assert.Equal("INT (read-only)", items["LevelHierarchy"].Detail);
        Assert.Equal("function", items["GetAgent"].Kind);
        Assert.Equal("function", items["GetLevel"].Kind);
        Assert.Equal("function", items["GetLevelHierarchy"].Kind);
    }
}
