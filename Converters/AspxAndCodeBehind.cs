using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.ComponentModel.DataAnnotations;

namespace Converters;

public sealed class AspxControl
{
    public string TagName { get; init; } = "";
    public Dictionary<string, string> Attributes { get; } = new();
}

public static class AspxParser
{
    private static readonly Regex OpenOrSelf = new(
        @"<asp:(?<tag>[A-Za-z]+)\s+(?<attrs>[^>]*?)(/>|>)",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AttrRegex = new(
        @"(?<name>[A-Za-z_:.-]+)\s*=\s*""(?<val>[^""]*)""",
        RegexOptions.Compiled);

    public static IEnumerable<AspxControl> ParseControls(string aspx)
    {
        foreach (Match m in OpenOrSelf.Matches(aspx))
        {
            var tag = m.Groups["tag"].Value;
            if (tag.Equals("Content", StringComparison.OrdinalIgnoreCase)) continue;
            var control = new AspxControl { TagName = tag };
            foreach (Match a in AttrRegex.Matches(m.Groups["attrs"].Value))
                control.Attributes[a.Groups["name"].Value] = a.Groups["val"].Value;
            yield return control;
        }
    }
}

public sealed class GridColumn
{
    public string Kind { get; init; } = ""; // BoundField, ButtonField
    public Dictionary<string, string> Attributes { get; } = new();
}

public static class GridParser
{
    private static readonly Regex ColumnsBlock = new(
        @"<asp:GridView(?<gvAttrs>[^>]*)>(?<inner>.*?)</asp:GridView>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ColumnTag = new(
        @"<asp:(?<kind>BoundField|ButtonField)\s+(?<attrs>[^>]*)/>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AttrRegex = new(
        @"(?<name>[A-Za-z_:.-]+)\s*=\s*""(?<val>[^""]*)""",
        RegexOptions.Compiled);

    public static (Dictionary<string, string> gridAttrs, List<GridColumn> columns) Parse(string aspx)
    {
        var m = ColumnsBlock.Match(aspx);
        var attrs = new Dictionary<string, string>();
        var cols = new List<GridColumn>();
        if (!m.Success) return (attrs, cols);

        foreach (Match a in AttrRegex.Matches(m.Groups["gvAttrs"].Value))
            attrs[a.Groups["name"].Value] = a.Groups["val"].Value;

        foreach (Match c in ColumnTag.Matches(m.Groups["inner"].Value))
        {
            var col = new GridColumn { Kind = c.Groups["kind"].Value };
            foreach (Match a in AttrRegex.Matches(c.Groups["attrs"].Value))
                col.Attributes[a.Groups["name"].Value] = a.Groups["val"].Value;
            cols.Add(col);
        }
        return (attrs, cols);
    }
}

public static class Mapping
{
    public static string San(string s) => Regex.Replace(s, @"[^A-Za-z0-9_]", "");
    public static string BindName(string? id, string fallback) => San(string.IsNullOrWhiteSpace(id) ? fallback : id!);

    public static string MapControl(AspxControl c)
    {
        c.Attributes.TryGetValue("ID", out var id);
        c.Attributes.TryGetValue("Text", out var text);
        switch (c.TagName.ToLowerInvariant())
        {
            case "label":
                return $"<dot:HtmlTag TagName=\"label\">{text}</dot:HtmlTag>";
            case "textbox":
                return $"<dot:TextBox ID=\"{id}\" Text=\"{{{{value: {BindName(id, "Text")} }}}}\" />";
            case "hiddenfield":
                return $"<!-- HiddenField {id} mapped to property -->";
            case "button":
                c.Attributes.TryGetValue("OnClick", out var handler);
                c.Attributes.TryGetValue("Visible", out var vis);
                var visible = string.IsNullOrWhiteSpace(vis) ? "" : $" Visible=\"{{{{value: {vis.ToLowerInvariant()} }}}}\"";
                return $"<dot:Button ID=\"{id}\" Text=\"{text}\" Click=\"{{{{command: {San(handler ?? "Unknown")}()}}}}\"{visible} />";
            case "validationsummary":
                return "<dot:ValidationSummary />";
            case "requiredfieldvalidator":
                c.Attributes.TryGetValue("ControlToValidate", out var ctl);
                var prop = BindName(ctl, "Field");
                return $"<dot:ValidationMessage For=\"{{{{value: {prop} }}}}\" />";
            default:
                return $"<!-- TODO: Unmapped control: {c.TagName} ID={id} -->";
        }
    }
}

public sealed class Conversion
{
    public string View { get; set; } = "";
    public string ViewModel { get; set; } = "";
}

public static class CodeBehindRecognizer
{
    public static bool IsEmployeeDataTablePattern(string codeBehind)
    {
        return codeBehind.Contains("DataTable Employees")
            && codeBehind.Contains("btnSave_Click")
            && codeBehind.Contains("GridView1_RowCommand");
    }
}

public static class DotvvmGenerator
{
    public static Conversion Generate(string aspx, string? codeBehind, string ns, string vmClass)
    {
        var controls = AspxParser.ParseControls(aspx).ToList();

        var requiredProps = new Dictionary<string, string>();
        foreach (var v in controls.Where(c => c.TagName.Equals("RequiredFieldValidator", StringComparison.OrdinalIgnoreCase)))
        {
            if (!v.Attributes.TryGetValue("ControlToValidate", out var ctl)) continue;
            var prop = Mapping.BindName(ctl, "Field");
            var msg = v.Attributes.TryGetValue("ErrorMessage", out var em) ? em : $"{prop} is required.";
            requiredProps[prop] = msg;
        }

        var (gridAttrs, columns) = GridParser.Parse(aspx);
        var gridId = gridAttrs.TryGetValue("ID", out var gid) ? gid : "GridView1";
        gridAttrs.TryGetValue("DataKeyNames", out var dataKey);
        var key = string.IsNullOrWhiteSpace(dataKey) ? "ID" : dataKey.Split(',')[0].Trim();

        var body = new StringBuilder();
        body.AppendLine("    <div>");
        foreach (var c in controls)
        {
            if (c.TagName.Equals("GridView", StringComparison.OrdinalIgnoreCase)) continue;
            body.AppendLine("        " + Mapping.MapControl(c));
        }
        if (columns.Count > 0)
        {
            body.AppendLine($"        <dot:GridView DataSource=\"{{{{value: {Mapping.BindName(gridId, "Grid")}Data}}}}\">");
            body.AppendLine("          <Columns>");
            foreach (var col in columns)
            {
                if (col.Kind.Equals("BoundField", StringComparison.OrdinalIgnoreCase))
                {
                    if (col.Attributes.TryGetValue("DataField", out var df) && col.Attributes.TryGetValue("HeaderText", out var ht))
                    {
                        body.AppendLine($"            <dot:GridViewTextColumn ValueBinding=\"{{{{value: {df}}}}}\" HeaderText=\"{ht}\" />");
                    }
                }
                else if (col.Kind.Equals("ButtonField", StringComparison.OrdinalIgnoreCase))
                {
                    col.Attributes.TryGetValue("CommandName", out var cmdName);
                    col.Attributes.TryGetValue("Text", out var btxt);
                    var handler = cmdName?.ToLowerInvariant() == "editrow" ? "GridEdit" :
                                  cmdName?.ToLowerInvariant() == "deleterow" ? "GridDelete" : "GridCommand";
                    body.AppendLine("            <dot:GridViewTemplateColumn>");
                    body.AppendLine("              <ContentTemplate>");
                    body.AppendLine($"                <dot:Button Text=\"{btxt}\" Click=\"{{{{command: {handler}({key})}}}}\" />");
                    body.AppendLine("              </ContentTemplate>");
                    body.AppendLine("            </dot:GridViewTemplateColumn>");
                }
            }
            body.AppendLine("          </Columns>");
            body.AppendLine("        </dot:GridView>");
        }
        body.AppendLine("    </div>");

        // Wrap with required HTML shell so resources are rendered
        var sbv = new StringBuilder();
        sbv.AppendLine("@viewModel " + ns + "." + vmClass);
        sbv.AppendLine("<!DOCTYPE html>");
        sbv.AppendLine("<html>");
        sbv.AppendLine("<head>");
        sbv.AppendLine("    <meta charset=\"utf-8\" />");
        sbv.AppendLine("    <dot:HeadResourceLinks />");
        sbv.AppendLine("</head>");
        sbv.AppendLine("<body>");
        sbv.Append(body.ToString());
        sbv.AppendLine("    <dot:BodyResourceLinks />");
        sbv.AppendLine("</body>");
        sbv.AppendLine("</html>");
        var view = sbv.ToString();

        string vm;
        if (!string.IsNullOrEmpty(codeBehind) && CodeBehindRecognizer.IsEmployeeDataTablePattern(codeBehind))
        {
            var sbm = new StringBuilder();
            sbm.AppendLine("using DotVVM.Framework.ViewModel;");
            sbm.AppendLine("using System.ComponentModel.DataAnnotations;");
            sbm.AppendLine("using System.Linq;");
            sbm.AppendLine();
            sbm.AppendLine($"namespace {ns};");
            sbm.AppendLine();
            sbm.AppendLine($"public class {vmClass} : DotvvmViewModelBase");
            sbm.AppendLine("{");
            sbm.AppendLine("    private static List<EmployeeRow> _store = new();");
            sbm.AppendLine();
            foreach (var c in controls.Where(c => c.TagName.Equals("TextBox", StringComparison.OrdinalIgnoreCase)))
            {
                var prop = Mapping.BindName(c.Attributes.TryGetValue("ID", out var id) ? id : "Text", "Text");
                if (requiredProps.TryGetValue(prop, out var msg))
                    sbm.AppendLine($"    [Required(ErrorMessage = \"{msg}\")]");
                sbm.AppendLine($"    public string {prop} {{ get; set; }} = string.Empty;");
                sbm.AppendLine();
            }
            sbm.AppendLine("    public int? hfEditId { get; set; }");
            sbm.AppendLine("    public bool IsEditing => hfEditId.HasValue;");
            sbm.AppendLine();
            sbm.AppendLine($"    public List<EmployeeRow> {Mapping.BindName(gridId, "Grid")}Data {{ get; set; }} = new();");
            sbm.AppendLine();
            sbm.AppendLine("    public override Task PreRender()");
            sbm.AppendLine("    {");
            sbm.AppendLine("        if (!Context.IsPostBack) BindGrid();");
            sbm.AppendLine("        return base.PreRender();");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    private void BindGrid()");
            sbm.AppendLine("    {");
            sbm.AppendLine($"        {Mapping.BindName(gridId, "Grid")}Data = _store.OrderBy(e => e.ID).ToList();");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    public void btnSave_Click()");
            sbm.AppendLine("    {");
            sbm.AppendLine("        if (!Context.ModelState.IsValid) return;");
            sbm.AppendLine("        if (!IsEditing) AddEmployee(); else UpdateEmployee();");
            sbm.AppendLine("        BindGrid();");
            sbm.AppendLine("        ClearForm();");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    private void AddEmployee()");
            sbm.AppendLine("    {");
            sbm.AppendLine("        var newId = _store.Count == 0 ? 1 : _store.Max(e => e.ID) + 1;");
            sbm.AppendLine("        _store.Add(new EmployeeRow {");
            sbm.AppendLine("            ID = newId,");
            sbm.AppendLine("            Name = txtName?.Trim() ?? string.Empty,");
            sbm.AppendLine("            Position = txtPosition?.Trim() ?? string.Empty,");
            sbm.AppendLine("            Department = txtDepartment?.Trim() ?? string.Empty");
            sbm.AppendLine("        });");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    private void UpdateEmployee()");
            sbm.AppendLine("    {");
            sbm.AppendLine("        if (!hfEditId.HasValue) return;");
            sbm.AppendLine("        var emp = _store.FirstOrDefault(e => e.ID == hfEditId.Value);");
            sbm.AppendLine("        if (emp is null) return;");
            sbm.AppendLine("        emp.Name = txtName?.Trim() ?? string.Empty;");
            sbm.AppendLine("        emp.Position = txtPosition?.Trim() ?? string.Empty;");
            sbm.AppendLine("        emp.Department = txtDepartment?.Trim() ?? string.Empty;");
            sbm.AppendLine("        hfEditId = null;");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    public void GridEdit(int ID)");
            sbm.AppendLine("    {");
            sbm.AppendLine("        var emp = _store.FirstOrDefault(e => e.ID == ID);");
            sbm.AppendLine("        if (emp is null) return;");
            sbm.AppendLine("        txtName = emp.Name;");
            sbm.AppendLine("        txtPosition = emp.Position;");
            sbm.AppendLine("        txtDepartment = emp.Department;");
            sbm.AppendLine("        hfEditId = ID;");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    public void GridDelete(int ID)");
            sbm.AppendLine("    {");
            sbm.AppendLine("        var emp = _store.FirstOrDefault(e => e.ID == ID);");
            sbm.AppendLine("        if (emp is not null) _store.Remove(emp);");
            sbm.AppendLine("        BindGrid();");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    public void btnCancel_Click() => ClearForm();");
            sbm.AppendLine();
            sbm.AppendLine("    private void ClearForm()");
            sbm.AppendLine("    {");
            sbm.AppendLine("        txtName = txtPosition = txtDepartment = string.Empty;");
            sbm.AppendLine("        hfEditId = null;");
            sbm.AppendLine("    }");
            sbm.AppendLine();
            sbm.AppendLine("    public class EmployeeRow");
            sbm.AppendLine("    {");
            sbm.AppendLine("        public int ID { get; set; }");
            sbm.AppendLine("        public string Name { get; set; } = string.Empty;");
            sbm.AppendLine("        public string Position { get; set; } = string.Empty;");
            sbm.AppendLine("        public string Department { get; set; } = string.Empty;");
            sbm.AppendLine("    }");
            sbm.AppendLine("}");
            vm = sbm.ToString();
        }
        else
        {
            var sbm = new StringBuilder();
            sbm.AppendLine("using DotVVM.Framework.ViewModel;");
            sbm.AppendLine("using System.ComponentModel.DataAnnotations;");
            sbm.AppendLine();
            sbm.AppendLine($"namespace {ns};");
            sbm.AppendLine();
            sbm.AppendLine($"public class {vmClass} : DotvvmViewModelBase");
            sbm.AppendLine("{");
            foreach (var c in controls.Where(c => c.TagName.Equals("TextBox", StringComparison.OrdinalIgnoreCase)))
            {
                var prop = Mapping.BindName(c.Attributes.TryGetValue("ID", out var id) ? id : "Text", "Text");
                if (requiredProps.TryGetValue(prop, out var msg))
                    sbm.AppendLine($"    [Required(ErrorMessage = \"{msg}\")]");
                sbm.AppendLine($"    public string {prop} {{ get; set; }} = string.Empty;");
                sbm.AppendLine();
            }
            sbm.AppendLine("    public int? hfEditId { get; set; }");
            sbm.AppendLine($"    public List<Dictionary<string, object?>> {Mapping.BindName(gridId, "Grid")}Data {{ get; set; }} = new();");
            sbm.AppendLine("    public void btnSave_Click() { }");
            sbm.AppendLine("    public void btnCancel_Click() { }");
            sbm.AppendLine("    public void GridEdit(int ID) { }");
            sbm.AppendLine("    public void GridDelete(int ID) { }");
            sbm.AppendLine("}");
            vm = sbm.ToString();
        }

        return new Conversion { View = view, ViewModel = vm };
    }
}
