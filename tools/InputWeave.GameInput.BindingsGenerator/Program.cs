using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

try
{
    GeneratorOptions options = GeneratorOptions.Parse(args);
    string headerText = File.ReadAllText(options.HeaderPath, Encoding.UTF8);
    string[] extraHeaderTexts = [.. options.ExtraHeaderPaths.Select(path => File.ReadAllText(path, Encoding.UTF8))];
    IReadOnlyList<EnumDefinition> enums = GameInputHeaderParser.ParseEnums(headerText);
    AbiManifest manifest = GameInputHeaderParser.ParseAbiManifest(headerText, extraHeaderTexts, enums);
    if (manifest.ApiVersion != 4)
    {
        throw new InvalidOperationException("目前繫結產生器僅支援 GameInput API 4；不得產生舊版介面或混用不同版本的 ABI。");
    }
    GameInputXmlDocsCatalog docs = GameInputXmlDocsCatalog.Load(options.DocsPath);

    WriteUtf8NoBom(options.OutputPath, GameInputEnumWriter.Write(enums, options.Namespace, docs));

    if (!string.IsNullOrWhiteSpace(options.ManifestPath))
    {
        string manifestJson = JsonSerializer.Serialize(manifest, ManifestJsonContext.Default.AbiManifest);
        WriteUtf8NoBom(options.ManifestPath, manifestJson + Environment.NewLine);
    }

    if (!string.IsNullOrWhiteSpace(options.InteropOutputDir))
    {
        GameInputInteropWriter.WriteAll(manifest, options.Namespace, options.InteropOutputDir, docs);
    }

    string headerHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(options.HeaderPath)));
    Console.WriteLine($"已產生 {enums.Count} 個 GameInput enum。");
    if (!string.IsNullOrWhiteSpace(options.ManifestPath))
    {
        Console.WriteLine($"已產生 GameInput ABI manifest：{options.ManifestPath}");
    }

    if (!string.IsNullOrWhiteSpace(options.InteropOutputDir))
    {
        Console.WriteLine($"已產生 GameInput 低階 interop：{options.InteropOutputDir}");
    }

    Console.WriteLine($"GameInput.h SHA256: {headerHash}");
    return 0;
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    Console.Error.WriteLine($"產生 GameInput 繫結失敗：{ex.Message}");
    return 1;
}

static void WriteUtf8NoBom(string path, string content)
{
    string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    File.WriteAllText(path, NormalizeToCrlf(content), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
}

static string NormalizeToCrlf(string value)
{
    string normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
    return normalized.Replace("\n", "\r\n", StringComparison.Ordinal);
}

internal sealed record GeneratorOptions(string HeaderPath, IReadOnlyList<string> ExtraHeaderPaths, string OutputPath, string? ManifestPath, string? InteropOutputDir, string Namespace, string DocsPath)
{
    public static GeneratorOptions Parse(string[] args)
    {
        string? header = null;
        List<string> extraHeaders = [];
        string? output = null;
        string? manifest = null;
        string? interopOutputDir = null;
        string? docs = null;
        string ns = GeneratorDefaults.Namespace;

        for (int index = 0; index < args.Length; index++)
        {
            string current = args[index];
            string ReadValue()
            {
                if (index + 1 >= args.Length)
                {
                    throw new ArgumentException($"參數 {current} 缺少值。");
                }

                index++;
                return args[index];
            }

            switch (current)
            {
                case "--header":
                    header = ReadValue();
                    break;
                case "--extra-header":
                    extraHeaders.Add(ReadValue());
                    break;
                case "--output":
                    output = ReadValue();
                    break;
                case "--manifest":
                    manifest = ReadValue();
                    break;
                case "--interop-output-dir":
                    interopOutputDir = ReadValue();
                    break;
                case "--docs":
                    docs = ReadValue();
                    break;
                case "--namespace":
                    ns = ReadValue();
                    break;
                case "--help":
                case "-h":
                case "/?":
                    throw new ArgumentException("用法：--header <GameInput.h> [--extra-header <附屬標頭.h>] --output <GameInputEnums.g.cs> --docs <gameinput-xml-docs.json> [--manifest <gameinput-abi-manifest.json>] [--interop-output-dir <Generated 目錄>] [--namespace <命名空間>]");
                default:
                    throw new ArgumentException($"未知參數：{current}");
            }
        }

        if (string.IsNullOrWhiteSpace(header))
        {
            throw new ArgumentException("必須指定 --header。");
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            throw new ArgumentException("必須指定 --output。");
        }

        if (string.IsNullOrWhiteSpace(docs))
        {
            throw new ArgumentException("必須指定 --docs。");
        }

        if (!File.Exists(header))
        {
            throw new FileNotFoundException("找不到 GameInput.h。", header);
        }

        List<string> resolvedExtraHeaders = [];
        foreach (string extraHeader in extraHeaders)
        {
            if (!File.Exists(extraHeader))
            {
                throw new FileNotFoundException("找不到指定的附屬標頭。", extraHeader);
            }

            resolvedExtraHeaders.Add(Path.GetFullPath(extraHeader));
        }

        return new GeneratorOptions(
            Path.GetFullPath(header),
            resolvedExtraHeaders,
            Path.GetFullPath(output),
            string.IsNullOrWhiteSpace(manifest) ? null : Path.GetFullPath(manifest),
            string.IsNullOrWhiteSpace(interopOutputDir) ? null : Path.GetFullPath(interopOutputDir),
            ns,
            Path.GetFullPath(docs));
    }
}

internal static class GeneratorDefaults
{
    public const string Namespace = "InputWeave.GameInput.Interop";
}

internal sealed class GameInputXmlDocsCatalog
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public Dictionary<string, string> Summaries { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, Dictionary<string, string>> Parameters { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Returns { get; set; } = new(StringComparer.Ordinal);

    public static GameInputXmlDocsCatalog Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("找不到 GameInput XML 文件目錄。", path);
        }

        GameInputXmlDocsCatalog? catalog = JsonSerializer.Deserialize<GameInputXmlDocsCatalog>(
            File.ReadAllText(path, Encoding.UTF8),
            s_jsonOptions) ?? throw new InvalidOperationException("GameInput XML 文件目錄格式無效。");
        catalog.Summaries = new Dictionary<string, string>(catalog.Summaries, StringComparer.Ordinal);
        catalog.Parameters = catalog.Parameters.ToDictionary(
            item => item.Key,
            item => new Dictionary<string, string>(item.Value, StringComparer.Ordinal),
            StringComparer.Ordinal);
        catalog.Returns = new Dictionary<string, string>(catalog.Returns, StringComparer.Ordinal);
        return catalog;
    }

    public string GetSummary(string id)
    {
        if (!Summaries.TryGetValue(id, out string? value) || string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"XML 文件目錄缺少 {id} 的 summary。");
        }

        return value;
    }

    public string GetParameter(string id, string name)
    {
        if (!Parameters.TryGetValue(id, out Dictionary<string, string>? parameters) ||
            !parameters.TryGetValue(name, out string? value) ||
            string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"XML 文件目錄缺少 {id} 參數 {name} 的說明。");
        }

        return value;
    }

    public string GetReturns(string id)
    {
        if (!Returns.TryGetValue(id, out string? value) || string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"XML 文件目錄缺少 {id} 的 returns。");
        }

        return value;
    }
}

internal static class XmlDocWriter
{
    public static void AppendDocumentation(
        StringBuilder builder,
        GameInputXmlDocsCatalog docs,
        string id,
        string indent,
        IReadOnlyList<string>? parameters = null,
        bool hasReturn = false)
    {
        AppendSummary(builder, docs.GetSummary(id), indent);

        if (parameters is not null)
        {
            foreach (string parameter in parameters)
            {
                builder.AppendLine($"{indent}/// <param name=\"{parameter}\">{Escape(docs.GetParameter(id, parameter))}</param>");
            }
        }

        if (hasReturn)
        {
            builder.AppendLine($"{indent}/// <returns>{Escape(docs.GetReturns(id))}</returns>");
        }
    }

    private static void AppendSummary(StringBuilder builder, string summary, string indent)
    {
        builder.AppendLine($"{indent}/// <summary>");
        builder.AppendLine($"{indent}/// {Escape(summary)}");
        builder.AppendLine($"{indent}/// </summary>");
    }

    private static string Escape(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }
}

internal static partial class GameInputHeaderParser
{
    private static readonly Regex s_enumRegex = EnumRegex();
    private static readonly Regex s_structRegex = StructRegex();
    private static readonly Regex s_interfaceRegex = InterfaceRegex();
    private static readonly Regex s_callbackRegex = CallbackRegex();
    private static readonly Regex s_hresultRegex = HResultRegex();
    private static readonly Regex s_constantRegex = ConstantRegex();

    public static IReadOnlyList<EnumDefinition> ParseEnums(string headerText)
    {
        List<EnumDefinition> enums = [];
        MatchCollection matches = s_enumRegex.Matches(headerText);

        foreach (Match match in matches)
        {
            string name = match.Groups["name"].Value;
            string body = match.Groups["body"].Value;
            bool isFlags = headerText.Contains($"DEFINE_ENUM_FLAG_OPERATORS({name})", StringComparison.Ordinal);
            IReadOnlyList<EnumMemberDefinition> members = ParseMembers(body);
            enums.Add(new EnumDefinition(name, isFlags, members));
        }

        return enums.Count == 0 ? throw new InvalidOperationException("GameInput.h 未找到任何 enum。") : (IReadOnlyList<EnumDefinition>)enums;
    }

    public static AbiManifest ParseAbiManifest(string headerText, IReadOnlyList<string> extraHeaderTexts, IReadOnlyList<EnumDefinition> enums)
    {
        List<InterfaceDefinition> interfaces = ParseInterfaces(headerText);
        HashSet<string> interfaceNames = new(interfaces.Select(static item => item.Name), StringComparer.Ordinal);
        foreach (string extraHeaderText in extraHeaderTexts)
        {
            foreach (InterfaceDefinition extraInterface in ParseInterfaces(extraHeaderText))
            {
                if (interfaceNames.Add(extraInterface.Name))
                {
                    interfaces.Add(extraInterface);
                }
            }
        }

        return new AbiManifest(
            ApiVersion: int.Parse(Regex.Match(headerText, @"#define GAMEINPUT_API_VERSION (\d+)").Groups[1].Value, CultureInfo.InvariantCulture),
            Enums: enums,
            Structs: ParseStructs(headerText),
            Callbacks: ParseCallbacks(headerText),
            Interfaces: interfaces,
            HResults: ParseHResults(headerText),
            Constants: ParseConstants(headerText),
            Functions: FunctionRegex().Matches(headerText).Select(match => new FunctionDefinition(
                match.Groups["name"].Value,
                NormalizeWhitespace(match.Groups["parameters"].Value),
                match.Groups["kind"].Value.StartsWith("inline", StringComparison.Ordinal))).ToArray());
    }

    private static List<EnumMemberDefinition> ParseMembers(string body)
    {
        List<EnumMemberDefinition> members = [];
        long nextValue = 0;

        foreach (string rawLine in body.Split('\n'))
        {
            string line = rawLine.Split("//", 2, StringSplitOptions.None)[0].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            line = line.TrimEnd(',');
            string[] parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            string name = parts[0];
            long value = parts.Length == 2 ? EvaluateInteger(parts[1]) : nextValue;
            members.Add(new EnumMemberDefinition(name, value));
            nextValue = value + 1;
        }

        return members;
    }

    private static long EvaluateInteger(string expression)
    {
        string value = expression.Trim().TrimEnd('L', 'l', 'U', 'u');

        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            ulong parsed = ulong.Parse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return parsed > int.MaxValue ? unchecked((int)parsed) : (long)parsed;
        }

        return long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static List<StructDefinition> ParseStructs(string headerText)
    {
        List<StructDefinition> structs = [];
        foreach (Match match in s_structRegex.Matches(headerText))
        {
            string name = match.Groups["name"].Value;
            string body = match.Groups["body"].Value;
            structs.Add(new StructDefinition(name, NormalizeDeclarationLines(body)));
        }

        return structs;
    }

    private static List<CallbackDefinition> ParseCallbacks(string headerText)
    {
        List<CallbackDefinition> callbacks = [];
        foreach (Match match in s_callbackRegex.Matches(headerText))
        {
            callbacks.Add(new CallbackDefinition(
                match.Groups["name"].Value,
                NormalizeDeclarationLines(match.Groups["body"].Value)));
        }

        return callbacks;
    }

    private static List<InterfaceDefinition> ParseInterfaces(string headerText)
    {
        List<InterfaceDefinition> interfaces = [];
        foreach (Match match in s_interfaceRegex.Matches(headerText))
        {
            string name = match.Groups["name"].Value;
            string iid = match.Groups["iid"].Value.ToUpperInvariant();
            IReadOnlyList<InterfaceMethodDefinition> methods = ParseInterfaceMethods(match.Groups["body"].Value);
            interfaces.Add(new InterfaceDefinition(name, iid, methods));
        }

        return interfaces;
    }

    private static List<InterfaceMethodDefinition> ParseInterfaceMethods(string body)
    {
        List<InterfaceMethodDefinition> methods = [];
        List<string> current = [];
        foreach (string rawLine in body.Split('\n'))
        {
            string line = StripLineComment(rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            current.Add(line);
            if (!line.EndsWith("PURE;", StringComparison.Ordinal))
            {
                continue;
            }

            string signature = NormalizeWhitespace(string.Join(" ", current));
            string name = ExtractMethodName(signature);
            methods.Add(new InterfaceMethodDefinition(name, signature));
            current.Clear();
        }

        return methods;
    }

    private static List<HResultDefinition> ParseHResults(string headerText)
    {
        List<HResultDefinition> hresults = [];
        foreach (Match match in s_hresultRegex.Matches(headerText))
        {
            hresults.Add(new HResultDefinition(match.Groups["name"].Value, match.Groups["value"].Value.ToUpperInvariant()));
        }

        return hresults;
    }

    private static List<ConstantDefinition> ParseConstants(string headerText)
    {
        List<ConstantDefinition> constants = [];
        foreach (Match match in s_constantRegex.Matches(headerText))
        {
            constants.Add(new ConstantDefinition(match.Groups["name"].Value, NormalizeWhitespace(match.Groups["value"].Value), match.Groups["type"].Value));
        }

        foreach (Match match in Regex.Matches(headerText, @"constexpr GUID (?<name>GAMEINPUT_\w+)\s*=\s*\{(?<value>.*?)\};"))
        {
            string[] parts = Regex.Matches(match.Groups["value"].Value, @"0x([0-9A-Fa-f]+)").Select(item => item.Groups[1].Value).ToArray();
            if (parts.Length != 11)
            {
                throw new InvalidOperationException("GUID 常數格式不正確。");
            }
            string value = $"{parts[0].PadLeft(8, '0')}-{parts[1].PadLeft(4, '0')}-{parts[2].PadLeft(4, '0')}-{parts[3]}{parts[4]}-{string.Concat(parts.Skip(5))}";
            constants.Add(new ConstantDefinition(match.Groups["name"].Value, value, "GUID"));
        }
        return constants;
    }

    private static List<string> NormalizeDeclarationLines(string body)
    {
        List<string> lines = [];
        foreach (string rawLine in body.Split('\n'))
        {
            string line = StripLineComment(rawLine).Trim();
            if (line.Length == 0 || line is "union" or "{" or "}" || line.StartsWith('}'))
            {
                continue;
            }

            lines.Add(NormalizeWhitespace(line.TrimEnd(',')));
        }

        return lines;
    }

    private static string StripLineComment(string value)
    {
        return value.Split("//", 2, StringSplitOptions.None)[0];
    }

    private static string NormalizeWhitespace(string value)
    {
        return WhitespaceRegex().Replace(value, " ").Trim();
    }

    private static string ExtractMethodName(string signature)
    {
        Match method = InterfaceMethodNameRegex().Match(signature);
        return !method.Success ? throw new InvalidOperationException($"無法解析 COM 方法名稱：{signature}") : method.Groups["name"].Value;
    }

    [GeneratedRegex(@"enum\s+(?<name>GameInput\w+)\s*\{(?<body>.*?)\};", RegexOptions.Singleline)]
    private static partial Regex EnumRegex();

    [GeneratedRegex(@"(?<kind>STDAPI|inline HRESULT)\s+(?<name>GameInput\w+)\s*\((?<parameters>.*?)\)\s*(?:;|\{)", RegexOptions.Singleline)]
    private static partial Regex FunctionRegex();

    [GeneratedRegex(@"struct\s+(?<name>GameInput\w+)\s*\{(?<body>.*?)\};", RegexOptions.Singleline)]
    private static partial Regex StructRegex();

    [GeneratedRegex(@"DECLARE_INTERFACE_IID_\(?(?<name>IGameInput\w*)\s*,\s*IUnknown\s*,\s*""(?<iid>[0-9A-Fa-f\-]+)""\)\s*\{(?<body>.*?)\};", RegexOptions.Singleline)]
    private static partial Regex InterfaceRegex();

    [GeneratedRegex(@"typedef\s+void\s+\(CALLBACK\*\s*(?<name>GameInput\w+Callback)\)\((?<body>.*?)\);", RegexOptions.Singleline)]
    private static partial Regex CallbackRegex();

    [GeneratedRegex(@"const\s+HRESULT\s+(?<name>GAMEINPUT_E_\w+)\s*=\s*_HRESULT_TYPEDEF_\(0x(?<value>[0-9A-Fa-f]+)L\);")]
    private static partial Regex HResultRegex();

    [GeneratedRegex(@"const\s+(?<type>uint32_t|LONG|GameInputGamepadButtons)\s+(?<name>\w+)\s*=\s*(?<value>[^;]+);", RegexOptions.Singleline)]
    private static partial Regex ConstantRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"IFACEMETHOD(?:_\([^,]+,\s*(?<name>\w+)\)|\((?<name>\w+)\))")]
    private static partial Regex InterfaceMethodNameRegex();
}

internal static class GameInputEnumWriter
{
    public static string Write(IReadOnlyList<EnumDefinition> enums, string ns, GameInputXmlDocsCatalog docs)
    {
        StringBuilder builder = CreateGeneratedBuilder();
        AppendFileScopedNamespace(builder, ns);

        foreach (EnumDefinition enumDefinition in enums)
        {
            XmlDocWriter.AppendDocumentation(builder, docs, enumDefinition.Name, string.Empty);
            if (enumDefinition.IsFlags)
            {
                builder.AppendLine("[System.Flags]");
            }

            builder.AppendLine("public enum " + enumDefinition.Name);
            builder.AppendLine("{");

            for (int index = 0; index < enumDefinition.Members.Count; index++)
            {
                EnumMemberDefinition member = enumDefinition.Members[index];
                string separator = index == enumDefinition.Members.Count - 1 ? string.Empty : ",";
                XmlDocWriter.AppendDocumentation(builder, docs, $"{enumDefinition.Name}.{member.Name}", "    ");
                builder.AppendLine($"    {member.Name} = {FormatValue(member.Value)}{separator}");
            }

            builder.AppendLine("}");
            builder.AppendLine();
        }

        TrimLastBlankLine(builder);
        return builder.ToString();
    }

    private static string FormatValue(long value)
    {
        return value < 0
            ? value.ToString(CultureInfo.InvariantCulture)
            : value > int.MaxValue
            ? $"unchecked((int)0x{unchecked((uint)value):X8})"
            : value.ToString(CultureInfo.InvariantCulture);
    }

    internal static StringBuilder CreateGeneratedBuilder()
    {
        StringBuilder builder = new();
        builder.AppendLine("// <auto-generated />");
        builder.AppendLine("// 此檔案由 InputWeave.GameInput.BindingsGenerator 依 Microsoft GameInput.h 產生。");
        builder.AppendLine("#nullable enable");
        builder.AppendLine();
        return builder;
    }

    internal static void AppendFileScopedNamespace(StringBuilder builder, string ns)
    {
        builder.AppendLine("namespace " + ns + ";");
        builder.AppendLine();
    }

    internal static void TrimLastBlankLine(StringBuilder builder)
    {
        if (builder.Length >= Environment.NewLine.Length)
        {
            builder.Length -= Environment.NewLine.Length;
        }
    }
}

internal static partial class GameInputInteropWriter
{
    private static readonly Dictionary<string, string> s_knownTypeAliases = new(StringComparer.Ordinal)
    {
        ["APP_LOCAL_DEVICE_ID"] = "AppLocalDeviceId",
        ["GUID"] = "Guid",
        ["bool"] = "bool",
        ["float"] = "float",
        ["int32_t"] = "int",
        ["int64_t"] = "long",
        ["uint8_t"] = "byte",
        ["uint16_t"] = "ushort",
        ["uint32_t"] = "uint",
        ["uint64_t"] = "ulong",
        ["size_t"] = "UIntPtr"
    };

    public static void WriteAll(AbiManifest manifest, string ns, string outputDir, GameInputXmlDocsCatalog docs)
    {
        Directory.CreateDirectory(outputDir);
        WriteFile(outputDir, "GameInputConstants.g.cs", WriteConstants(manifest, ns, docs));
        WriteFile(outputDir, "GameInputHResult.g.cs", WriteHResults(manifest, ns, docs));
        WriteFile(outputDir, "GameInputIids.g.cs", WriteIids(manifest, ns, docs));
        WriteFile(outputDir, "GameInputCallbacks.NetFramework.g.cs", WriteCallbacks(manifest, ns, docs));
        WriteFile(outputDir, "GameInputStructs.g.cs", WriteStructs(manifest, ns, docs));

        // 三個 TFM 共用裸 vtable 投影：.NET Framework 的 RCW 會綁定建立時的 COM apartment，
        // 而 GameInput 沒有跨 apartment 的 proxy，因此 net48 也不使用 [ComImport]。
        WriteFile(outputDir, "GameInputNativeInterfaces.g.cs", WriteVtableInterfaces(manifest, ns, docs));
        DeleteObsoleteFile(outputDir, "GameInputNativeInterfaces.NetFramework.g.cs");
        DeleteObsoleteFile(outputDir, "GameInputNativeInterfaces.Net10.g.cs");
    }

    private static void DeleteObsoleteFile(string outputDir, string fileName)
    {
        string path = Path.Combine(outputDir, fileName);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static void WriteFile(string outputDir, string fileName, string content)
    {
        string path = Path.Combine(outputDir, fileName);
        File.WriteAllText(path, NormalizeToCrlf(content), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string NormalizeToCrlf(string value)
    {
        string normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        return normalized.Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    private static string WriteConstants(AbiManifest manifest, string ns, GameInputXmlDocsCatalog docs)
    {
        int hapticLocations = GetConstant(manifest, "GAMEINPUT_HAPTIC_MAX_LOCATIONS");
        int hapticAudioEndpoint = GetConstant(manifest, "GAMEINPUT_HAPTIC_MAX_AUDIO_ENDPOINT_ID_SIZE");
        int maxSwitchStates = GetConstant(manifest, "GAMEINPUT_MAX_SWITCH_STATES");

        StringBuilder builder = GameInputEnumWriter.CreateGeneratedBuilder();
        GameInputEnumWriter.AppendFileScopedNamespace(builder, ns);
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputConstants", string.Empty);
        builder.AppendLine("public static class GameInputConstants");
        builder.AppendLine("{");
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputConstants.ApiVersion", "    ");
        builder.AppendLine($"    public const int ApiVersion = {manifest.ApiVersion};");
        builder.AppendLine();
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputConstants.DllName", "    ");
        builder.AppendLine("    public const string DllName = \"GameInput.dll\";");
        builder.AppendLine();
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputConstants.HapticMaxLocations", "    ");
        builder.AppendLine($"    public const int HapticMaxLocations = {hapticLocations};");
        builder.AppendLine();
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputConstants.HapticMaxAudioEndpointIdSize", "    ");
        builder.AppendLine($"    public const int HapticMaxAudioEndpointIdSize = {hapticAudioEndpoint};");
        builder.AppendLine();
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputConstants.MaxSwitchStates", "    ");
        builder.AppendLine($"    public const int MaxSwitchStates = {maxSwitchStates};");
        builder.AppendLine();
        foreach (ConstantDefinition constant in manifest.Constants)
        {
            XmlDocWriter.AppendDocumentation(builder, docs, $"GameInputConstants.{constant.Name}", "    ");
            string declaration;
            if (constant.Type == "GUID")
            {
                declaration = $"public static readonly System.Guid {constant.Name} = new(\"{constant.Value}\");";
            }
            else if (constant.Type == "GameInputGamepadButtons")
            {
                string expression = Regex.Replace(constant.Value, @"GameInput\w+", match => manifest.Constants.Any(item => item.Name == match.Value) ? match.Value : $"GameInputGamepadButtons.{match.Value}");
                declaration = $"public const GameInputGamepadButtons {constant.Name} = {expression};";
            }
            else
            {
                string type = constant.Type == "LONG" ? "int" : "uint";
                declaration = $"public const {type} {constant.Name} = {constant.Value};";
            }
            builder.AppendLine($"    {declaration}");
            builder.AppendLine();
        }
        TrimLastBlankLine(builder);
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string WriteHResults(AbiManifest manifest, string ns, GameInputXmlDocsCatalog docs)
    {
        StringBuilder builder = GameInputEnumWriter.CreateGeneratedBuilder();
        GameInputEnumWriter.AppendFileScopedNamespace(builder, ns);
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputHResult", string.Empty);
        builder.AppendLine("public static class GameInputHResult");
        builder.AppendLine("{");
        foreach (HResultDefinition hresult in manifest.HResults)
        {
            string managedName = ToHResultName(hresult.Name);
            XmlDocWriter.AppendDocumentation(builder, docs, $"GameInputHResult.{managedName}", "    ");
            builder.AppendLine($"    public const int {managedName} = unchecked((int)0x{hresult.Value});");
            builder.AppendLine();
        }

        TrimLastBlankLine(builder);
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string WriteIids(AbiManifest manifest, string ns, GameInputXmlDocsCatalog docs)
    {
        StringBuilder builder = GameInputEnumWriter.CreateGeneratedBuilder();
        builder.AppendLine("using System;");
        builder.AppendLine();
        GameInputEnumWriter.AppendFileScopedNamespace(builder, ns);
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputIids", string.Empty);
        builder.AppendLine("public static class GameInputIids");
        builder.AppendLine("{");
        foreach (InterfaceDefinition interfaceDefinition in manifest.Interfaces)
        {
            XmlDocWriter.AppendDocumentation(builder, docs, $"GameInputIids.{interfaceDefinition.Name}", "    ");
            builder.AppendLine($"    public static readonly Guid {interfaceDefinition.Name} = new(\"{interfaceDefinition.Iid}\");");
            builder.AppendLine();
        }

        TrimLastBlankLine(builder);
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string WriteCallbacks(AbiManifest manifest, string ns, GameInputXmlDocsCatalog docs)
    {
        StringBuilder builder = new();
        builder.AppendLine("#if NETFRAMEWORK");
        builder.Append(GameInputEnumWriter.CreateGeneratedBuilder().ToString());
        builder.AppendLine("using System;");
        builder.AppendLine("using System.Runtime.InteropServices;");
        builder.AppendLine();
        GameInputEnumWriter.AppendFileScopedNamespace(builder, ns);
        foreach (CallbackDefinition callback in manifest.Callbacks)
        {
            string declaration = GetCallbackDeclaration(callback.Name);
            DeclarationInfo declarationInfo = DeclarationInfo.Parse(declaration);
            XmlDocWriter.AppendDocumentation(builder, docs, callback.Name, string.Empty, declarationInfo.Parameters, declarationInfo.HasReturn);
            builder.AppendLine("[UnmanagedFunctionPointer(CallingConvention.StdCall)]");
            builder.AppendLine(declaration);
            builder.AppendLine();
        }

        TrimLastBlankLine(builder);
        builder.AppendLine();
        builder.AppendLine("#endif");
        return builder.ToString();
    }

    private static string WriteStructs(AbiManifest manifest, string ns, GameInputXmlDocsCatalog docs)
    {
        StringBuilder builder = GameInputEnumWriter.CreateGeneratedBuilder();
        builder.AppendLine("using System;");
        builder.AppendLine("using System.Runtime.InteropServices;");
        builder.AppendLine();
        GameInputEnumWriter.AppendFileScopedNamespace(builder, ns);
        WriteAppLocalDeviceId(builder, docs);

        foreach (StructDefinition structDefinition in manifest.Structs)
        {
            WriteStruct(builder, docs, structDefinition);
        }

        TrimLastBlankLine(builder);
        return builder.ToString();
    }

    private static void WriteAppLocalDeviceId(StringBuilder builder, GameInputXmlDocsCatalog docs)
    {
        XmlDocWriter.AppendDocumentation(builder, docs, "AppLocalDeviceId", string.Empty);
        builder.AppendLine("[StructLayout(LayoutKind.Sequential)]");
        builder.AppendLine("public unsafe struct AppLocalDeviceId");
        builder.AppendLine("{");
        XmlDocWriter.AppendDocumentation(builder, docs, "AppLocalDeviceId.Size", "    ");
        builder.AppendLine("    public const int Size = 32;");
        builder.AppendLine();
        XmlDocWriter.AppendDocumentation(builder, docs, "AppLocalDeviceId.Value", "    ");
        builder.AppendLine("    public fixed byte Value[Size];");
        builder.AppendLine("}");
        builder.AppendLine();
    }

    private static string WriteVtableInterfaces(AbiManifest manifest, string ns, GameInputXmlDocsCatalog docs)
    {
        StringBuilder builder = GameInputEnumWriter.CreateGeneratedBuilder();
        builder.AppendLine("using System;");
        builder.AppendLine("using System.Runtime.InteropServices;");
        builder.AppendLine();
        GameInputEnumWriter.AppendFileScopedNamespace(builder, ns);
        foreach (InterfaceDefinition interfaceDefinition in manifest.Interfaces)
        {
            WriteVtableStruct(builder, interfaceDefinition);
            WriteVtableWrapperStruct(builder, docs, interfaceDefinition);
        }

        TrimLastBlankLine(builder);
        return builder.ToString();
    }

    private static void WriteVtableStruct(StringBuilder builder, InterfaceDefinition interfaceDefinition)
    {
        builder.AppendLine("[StructLayout(LayoutKind.Sequential)]");
        builder.AppendLine($"internal unsafe struct {interfaceDefinition.Name}Vtbl");
        builder.AppendLine("{");
        builder.AppendLine("    public delegate* unmanaged[Stdcall]<IntPtr, Guid*, void**, int> QueryInterface;");
        builder.AppendLine("    public delegate* unmanaged[Stdcall]<IntPtr, uint> AddRef;");
        builder.AppendLine("    public delegate* unmanaged[Stdcall]<IntPtr, uint> Release;");
        foreach (InterfaceMethodDefinition method in interfaceDefinition.Methods)
        {
            VtableMethodPlan plan = VtableMethodPlan.Create(method.Name, GetMethodDeclaration(interfaceDefinition.Name + "." + method.Name));
            string parameterTypes = string.Join(", ", plan.Parameters.Select(p => p.VtableType));
            string typeArguments = plan.Parameters.Count == 0
                ? $"IntPtr, {plan.VtableReturnType}"
                : $"IntPtr, {parameterTypes}, {plan.VtableReturnType}";
            builder.AppendLine($"    public delegate* unmanaged[Stdcall]<{typeArguments}> {method.Name};");
        }

        builder.AppendLine("}");
        builder.AppendLine();
    }

    private static void WriteVtableWrapperStruct(StringBuilder builder, GameInputXmlDocsCatalog docs, InterfaceDefinition interfaceDefinition)
    {
        XmlDocWriter.AppendDocumentation(builder, docs, interfaceDefinition.Name, string.Empty);
        builder.AppendLine($"internal readonly unsafe struct {interfaceDefinition.Name}(IntPtr pointer) : IEquatable<{interfaceDefinition.Name}>");
        builder.AppendLine("{");
        builder.AppendLine("    /// <summary>");
        builder.AppendLine("    /// The native COM pointer held by this wrapper.");
        builder.AppendLine("    /// 這個包裝所持有的原生 COM 指標。");
        builder.AppendLine("    /// </summary>");
        builder.AppendLine("    public IntPtr Pointer { get; } = pointer;");
        builder.AppendLine();
        builder.AppendLine($"    private {interfaceDefinition.Name}Vtbl* Vtbl => ({interfaceDefinition.Name}Vtbl*)(*(void**)Pointer);");
        builder.AppendLine();
        builder.AppendLine("    /// <summary>");
        builder.AppendLine("    /// Calls QueryInterface on the native vtable to query another COM interface pointer.");
        builder.AppendLine("    /// 呼叫原生 vtable 的 QueryInterface，查詢另一個 COM 介面指標。");
        builder.AppendLine("    /// </summary>");
        builder.AppendLine("    /// <param name=\"iid\">The target interface identifier. 目標介面識別碼。</param>");
        builder.AppendLine("    /// <param name=\"result\">The queried interface pointer when successful. 成功時接收查詢到的介面指標。</param>");
        builder.AppendLine("    /// <returns>The HRESULT returned by QueryInterface. QueryInterface 回傳的 HRESULT。</returns>");
        builder.AppendLine("    public int QueryInterface(ref Guid iid, out IntPtr result)");
        builder.AppendLine("    {");
        builder.AppendLine("        void* rawResult = null;");
        builder.AppendLine("        int hResult;");
        builder.AppendLine("        fixed (Guid* iidPtr = &iid)");
        builder.AppendLine("        {");
        builder.AppendLine("            hResult = Vtbl->QueryInterface(Pointer, iidPtr, &rawResult);");
        builder.AppendLine("        }");
        builder.AppendLine();
        builder.AppendLine("        result = (IntPtr)rawResult;");
        builder.AppendLine("        return hResult;");
        builder.AppendLine("    }");
        builder.AppendLine();
        builder.AppendLine("    /// <summary>");
        builder.AppendLine("    /// Calls AddRef on the native vtable to increment the reference count.");
        builder.AppendLine("    /// 呼叫原生 vtable 的 AddRef，增加參考計數。");
        builder.AppendLine("    /// </summary>");
        builder.AppendLine("    /// <returns>The reference count after the call. 呼叫後的參考計數。</returns>");
        builder.AppendLine("    public uint AddRef()");
        builder.AppendLine("    {");
        builder.AppendLine("        return Vtbl->AddRef(Pointer);");
        builder.AppendLine("    }");
        builder.AppendLine();
        builder.AppendLine("    /// <summary>");
        builder.AppendLine("    /// Calls Release on the native vtable to decrement the reference count and release the native object when needed.");
        builder.AppendLine("    /// 呼叫原生 vtable 的 Release，減少參考計數並視需要釋放原生物件。");
        builder.AppendLine("    /// </summary>");
        builder.AppendLine("    /// <returns>The reference count after the call. 呼叫後的參考計數。</returns>");
        builder.AppendLine("    public uint Release()");
        builder.AppendLine("    {");
        builder.AppendLine("        return Vtbl->Release(Pointer);");
        builder.AppendLine("    }");
        builder.AppendLine();
        builder.AppendLine($"    /// <summary>");
        builder.AppendLine($"    /// Determines whether two {interfaceDefinition.Name} values point to the same native object.");
        builder.AppendLine($"    /// 比較兩個 {interfaceDefinition.Name} 是否指向同一個原生物件。");
        builder.AppendLine($"    /// </summary>");
        builder.AppendLine($"    /// <param name=\"other\">The other {interfaceDefinition.Name} to compare. 要比較的另一個 {interfaceDefinition.Name}。</param>");
        builder.AppendLine($"    /// <returns>Returns true when the native pointers are identical; otherwise returns false. 原生指標相同時傳回 true；否則傳回 false。</returns>");
        builder.AppendLine($"    public bool Equals({interfaceDefinition.Name} other)");
        builder.AppendLine("    {");
        builder.AppendLine("        return Pointer == other.Pointer;");
        builder.AppendLine("    }");
        builder.AppendLine();
        builder.AppendLine("    /// <inheritdoc />");
        builder.AppendLine("    public override bool Equals(object? obj)");
        builder.AppendLine("    {");
        builder.AppendLine($"        return obj is {interfaceDefinition.Name} other && Equals(other);");
        builder.AppendLine("    }");
        builder.AppendLine();
        builder.AppendLine("    /// <inheritdoc />");
        builder.AppendLine("    public override int GetHashCode()");
        builder.AppendLine("    {");
        builder.AppendLine("        return Pointer.GetHashCode();");
        builder.AppendLine("    }");
        builder.AppendLine();

        foreach (InterfaceMethodDefinition method in interfaceDefinition.Methods)
        {
            WriteVtableWrapperMethod(builder, docs, interfaceDefinition.Name, method.Name);
        }

        TrimLastBlankLine(builder);
        builder.AppendLine("}");
        builder.AppendLine();
    }

    private static void WriteVtableWrapperMethod(StringBuilder builder, GameInputXmlDocsCatalog docs, string interfaceName, string methodName)
    {
        string key = interfaceName + "." + methodName;
        VtableMethodPlan plan = VtableMethodPlan.Create(methodName, GetMethodDeclaration(key));

        DeclarationInfo declarationInfo = DeclarationInfo.Parse(plan.OriginalDeclaration);
        XmlDocWriter.AppendDocumentation(builder, docs, key, "    ", declarationInfo.Parameters, declarationInfo.HasReturn);

        string wrapperParameters = string.Join(", ", plan.Parameters.Select(p => p.WrapperParamText));
        builder.AppendLine($"    public unsafe {plan.WrapperReturnType} {methodName}({wrapperParameters})");
        builder.AppendLine("    {");
        foreach (string line in plan.RenderBody())
        {
            builder.AppendLine(line.Length == 0 ? string.Empty : "        " + line);
        }

        builder.AppendLine("    }");
        builder.AppendLine();
    }

    private static int GetConstant(AbiManifest manifest, string name)
    {
        ConstantDefinition? constant = manifest.Constants.FirstOrDefault(item => item.Name == name);
        return constant is null
            ? throw new InvalidOperationException($"GameInput.h 缺少必要常數 {name}。")
            : int.Parse(constant.Value, CultureInfo.InvariantCulture);
    }

    private static string GetCallbackDeclaration(string callbackName)
    {
        return callbackName switch
        {
            "GameInputReadingCallback" => "internal delegate void GameInputReadingCallback(ulong callbackToken, IntPtr context, IGameInputReading reading);",
            "GameInputDeviceCallback" => "internal delegate void GameInputDeviceCallback(ulong callbackToken, IntPtr context, GameInputDeviceEvent deviceEvent, IGameInputDevice device);",
            _ => throw new InvalidOperationException($"未支援的 GameInput callback：{callbackName}。")
        };
    }

    private static void WriteStruct(StringBuilder builder, GameInputXmlDocsCatalog docs, StructDefinition structDefinition)
    {
        if (structDefinition.Name == "GameInputForceFeedbackParams")
        {
            WriteForceFeedbackParams(builder, docs, structDefinition);
            return;
        }

        bool requiresUnsafe = structDefinition.Name == "GameInputControllerSwitchInfo";
        string declaration = requiresUnsafe
            ? $"public unsafe struct {structDefinition.Name}"
            : $"public struct {structDefinition.Name}";

        XmlDocWriter.AppendDocumentation(builder, docs, structDefinition.Name, string.Empty);
        if (structDefinition.Name == "GameInputHapticInfo")
        {
            builder.AppendLine("[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]");
        }
        else
        {
            builder.AppendLine("[StructLayout(LayoutKind.Sequential)]");
        }

        builder.AppendLine(declaration);
        builder.AppendLine("{");

        foreach (string member in structDefinition.Members)
        {
            WriteStructMember(builder, docs, structDefinition.Name, member);
        }

        TrimLastBlankLine(builder);
        builder.AppendLine("}");
        builder.AppendLine();
    }

    private static void WriteForceFeedbackParams(StringBuilder builder, GameInputXmlDocsCatalog docs, StructDefinition structDefinition)
    {
        string[] expectedMembers =
        [
            "GameInputForceFeedbackEffectKind kind;",
            "GameInputForceFeedbackConstantParams constant;",
            "GameInputForceFeedbackRampParams ramp;",
            "GameInputForceFeedbackPeriodicParams sineWave;",
            "GameInputForceFeedbackPeriodicParams squareWave;",
            "GameInputForceFeedbackPeriodicParams triangleWave;",
            "GameInputForceFeedbackPeriodicParams sawtoothUpWave;",
            "GameInputForceFeedbackPeriodicParams sawtoothDownWave;",
            "GameInputForceFeedbackConditionParams spring;",
            "GameInputForceFeedbackConditionParams friction;",
            "GameInputForceFeedbackConditionParams damper;",
            "GameInputForceFeedbackConditionParams inertia;"
        ];

        if (!expectedMembers.SequenceEqual(structDefinition.Members))
        {
            throw new InvalidOperationException("GameInputForceFeedbackParams union 結構與 generator 預期不一致。");
        }

        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputForceFeedbackParams", string.Empty);
        builder.AppendLine("[StructLayout(LayoutKind.Explicit)]");
        builder.AppendLine("public struct GameInputForceFeedbackParams");
        builder.AppendLine("{");
        XmlDocWriter.AppendDocumentation(builder, docs, "GameInputForceFeedbackParams.Kind", "    ");
        builder.AppendLine("    [FieldOffset(0)]");
        builder.AppendLine("    public GameInputForceFeedbackEffectKind Kind;");
        builder.AppendLine();
        foreach (string member in expectedMembers.Skip(1))
        {
            NativeMember parsed = ParseNativeMember(member);
            string managedName = ToPascalCase(parsed.Name);
            XmlDocWriter.AppendDocumentation(builder, docs, $"GameInputForceFeedbackParams.{managedName}", "    ");
            builder.AppendLine("    [FieldOffset(8)]");
            builder.AppendLine($"    public {ToManagedType(parsed.NativeType)} {managedName};");
            builder.AppendLine();
        }

        TrimLastBlankLine(builder);
        builder.AppendLine("}");
        builder.AppendLine();
    }

    private static void WriteStructMember(StringBuilder builder, GameInputXmlDocsCatalog docs, string structName, string member)
    {
        NativeMember parsed = ParseNativeMember(member);

        if (parsed.Name == "labels" && parsed.NativeType == "GameInputLabel" && parsed.ArraySize == "GAMEINPUT_MAX_SWITCH_STATES")
        {
            XmlDocWriter.AppendDocumentation(builder, docs, $"{structName}.Labels", "    ");
            builder.AppendLine("    public fixed int Labels[GameInputConstants.MaxSwitchStates];");
            builder.AppendLine();
            return;
        }

        if (parsed.Name == "audioEndpointId" && parsed.NativeType == "wchar_t" && parsed.ArraySize == "GAMEINPUT_HAPTIC_MAX_AUDIO_ENDPOINT_ID_SIZE")
        {
            XmlDocWriter.AppendDocumentation(builder, docs, $"{structName}.AudioEndpointId", "    ");
            builder.AppendLine("    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = GameInputConstants.HapticMaxAudioEndpointIdSize)]");
            builder.AppendLine("    public string AudioEndpointId;");
            builder.AppendLine();
            return;
        }

        if (parsed.Name == "locations" && parsed.NativeType == "GUID" && parsed.ArraySize == "GAMEINPUT_HAPTIC_MAX_LOCATIONS")
        {
            XmlDocWriter.AppendDocumentation(builder, docs, $"{structName}.Locations", "    ");
            builder.AppendLine("    [MarshalAs(UnmanagedType.ByValArray, SizeConst = GameInputConstants.HapticMaxLocations)]");
            builder.AppendLine("    public Guid[] Locations;");
            builder.AppendLine();
            return;
        }

        string managedType = ToManagedType(parsed.NativeType);
        string managedName = ToPascalCase(parsed.Name);
        XmlDocWriter.AppendDocumentation(builder, docs, $"{structName}.{managedName}", "    ");
        if (managedType == "bool")
        {
            builder.AppendLine("    [MarshalAs(UnmanagedType.I1)]");
        }

        builder.AppendLine($"    public {managedType} {managedName};");
        builder.AppendLine();
    }

    private static NativeMember ParseNativeMember(string member)
    {
        string cleaned = StripAnnotations(member).Trim().TrimEnd(';');
        Match arrayMatch = NativeArrayMemberRegex().Match(cleaned);
        if (arrayMatch.Success)
        {
            return new NativeMember(
                arrayMatch.Groups["type"].Value.Trim(),
                arrayMatch.Groups["name"].Value.Trim(),
                arrayMatch.Groups["size"].Value.Trim());
        }

        Match fieldMatch = NativeFieldMemberRegex().Match(cleaned);
        return !fieldMatch.Success
            ? throw new InvalidOperationException($"無法解析 struct 欄位：{member}")
            : new NativeMember(fieldMatch.Groups["type"].Value.Trim(), fieldMatch.Groups["name"].Value.Trim(), null);
    }

    private static string StripAnnotations(string value)
    {
        string current = value.Trim();
        while (true)
        {
            string next = LeadingAnnotationRegex().Replace(current, string.Empty);
            if (next == current)
            {
                return current.Replace("const ", string.Empty, StringComparison.Ordinal).Trim();
            }

            current = next;
        }
    }

    private static string ToManagedType(string nativeType)
    {
        string normalized = StripAnnotations(nativeType)
            .Replace("const ", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (normalized.EndsWith('*'))
        {
            return "IntPtr";
        }

        if (s_knownTypeAliases.TryGetValue(normalized, out string? alias))
        {
            return alias;
        }

        return normalized.StartsWith("GameInput", StringComparison.Ordinal)
            ? normalized
            : throw new InvalidOperationException($"未支援的 native type：{nativeType}");
    }

    private static string ToHResultName(string nativeName)
    {
        string value = nativeName["GAMEINPUT_E_".Length..].ToLowerInvariant();
        return string.Concat(value.Split('_').Select(CultureInfo.InvariantCulture.TextInfo.ToTitleCase));
    }

    private static string ToPascalCase(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        string result = char.ToUpperInvariant(value[0]) + value[1..];
        return result
            .Replace("Dpad", "DPad", StringComparison.Ordinal)
            .Replace("Pnp", "Pnp", StringComparison.Ordinal)
            .Replace("Id", "Id", StringComparison.Ordinal);
    }

    private static MethodDeclaration GetMethodDeclaration(string key)
    {
        return key switch
        {
            "IGameInput.GetCurrentTimestamp" => Method("ulong GetCurrentTimestamp();"),
            "IGameInput.GetCurrentReading" => Method("int GetCurrentReading(GameInputKind inputKind, IGameInputDevice? device, out IGameInputReading? reading);"),
            "IGameInput.GetNextReading" => Method("int GetNextReading(IGameInputReading referenceReading, GameInputKind inputKind, IGameInputDevice? device, out IGameInputReading? reading);"),
            "IGameInput.GetPreviousReading" => Method("int GetPreviousReading(IGameInputReading referenceReading, GameInputKind inputKind, IGameInputDevice? device, out IGameInputReading? reading);"),
            "IGameInput.RegisterReadingCallback" => Method("int RegisterReadingCallback(IGameInputDevice? device, GameInputKind inputKind, IntPtr context, [MarshalAs(UnmanagedType.FunctionPtr)] GameInputReadingCallback callbackFunc, out ulong callbackToken);"),
            "IGameInput.RegisterDeviceCallback" => Method("int RegisterDeviceCallback(IGameInputDevice? device, GameInputKind inputKind, IntPtr context, [MarshalAs(UnmanagedType.FunctionPtr)] GameInputDeviceCallback callbackFunc, out ulong callbackToken);"),
            "IGameInput.UnregisterCallback" => BoolMethod("bool UnregisterCallback(ulong callbackToken);"),
            "IGameInput.CreateDispatcher" => Method("int CreateDispatcher(out IGameInputDispatcher? dispatcher);"),
            "IGameInput.FindDeviceFromId" => Method("int FindDeviceFromId(ref AppLocalDeviceId value, out IGameInputDevice? device);"),
            "IGameInput.FindDeviceFromPlatformString" => Method("int FindDeviceFromPlatformString([MarshalAs(UnmanagedType.LPWStr)] string value, out IGameInputDevice? device);"),
            "IGameInput.CreateAggregateDevice" => Method("int CreateAggregateDevice(GameInputKind inputKind, out AppLocalDeviceId deviceId);"),
            "IGameInput.DisableAggregateDevice" => Method("int DisableAggregateDevice(ref AppLocalDeviceId deviceId);"),
            "IGameInputRawDeviceReport.GetDevice" => Method("void GetDevice(out IGameInputDevice? device);"),
            "IGameInputRawDeviceReport.GetReportInfo" => Method("void GetReportInfo(out GameInputRawDeviceReportInfo reportInfo);"),
            "IGameInputRawDeviceReport.GetRawDataSize" => Method("UIntPtr GetRawDataSize();"),
            "IGameInputRawDeviceReport.GetRawData" => Method("UIntPtr GetRawData(UIntPtr bufferSize, IntPtr buffer);"),
            "IGameInputRawDeviceReport.SetRawData" => BoolMethod("bool SetRawData(UIntPtr bufferSize, IntPtr buffer);"),
            "IGameInputReading.GetInputKind" => Method("GameInputKind GetInputKind();"),
            "IGameInputReading.GetTimestamp" => Method("ulong GetTimestamp();"),
            "IGameInputReading.GetDevice" => Method("void GetDevice(out IGameInputDevice? device);"),
            "IGameInputReading.GetControllerAxisCount" => Method("uint GetControllerAxisCount();"),
            "IGameInputReading.GetControllerAxisState" => Method("uint GetControllerAxisState(uint stateArrayCount, [Out] float[] stateArray);"),
            "IGameInputReading.GetControllerButtonCount" => Method("uint GetControllerButtonCount();"),
            "IGameInputReading.GetControllerButtonState" => Method("uint GetControllerButtonState(uint stateArrayCount, [Out] byte[] stateArray);"),
            "IGameInputReading.GetControllerSwitchCount" => Method("uint GetControllerSwitchCount();"),
            "IGameInputReading.GetControllerSwitchState" => Method("uint GetControllerSwitchState(uint stateArrayCount, [Out] GameInputSwitchPosition[] stateArray);"),
            "IGameInputReading.GetKeyCount" => Method("uint GetKeyCount();"),
            "IGameInputReading.GetKeyState" => Method("uint GetKeyState(uint stateArrayCount, [Out] GameInputKeyState[] stateArray);"),
            "IGameInputReading.GetMouseState" => BoolMethod("bool GetMouseState(out GameInputMouseState state);"),
            "IGameInputReading.GetSensorsState" => BoolMethod("bool GetSensorsState(out GameInputSensorsState state);"),
            "IGameInputReading.GetArcadeStickState" => BoolMethod("bool GetArcadeStickState(out GameInputArcadeStickState state);"),
            "IGameInputReading.GetFlightStickState" => BoolMethod("bool GetFlightStickState(out GameInputFlightStickState state);"),
            "IGameInputReading.GetGamepadState" => BoolMethod("bool GetGamepadState(out GameInputGamepadState state);"),
            "IGameInputReading.GetRacingWheelState" => BoolMethod("bool GetRacingWheelState(out GameInputRacingWheelState state);"),
            "IGameInputReading.GetRawReport" => BoolMethod("bool GetRawReport(out IGameInputRawDeviceReport? report);"),
            "IGameInputDevice.GetHapticInfo" => Method("int GetHapticInfo(IntPtr info);"),
            "IGameInputDevice.CreateForceFeedbackEffect" => Method("int CreateForceFeedbackEffect(uint motorIndex, IntPtr parameters, out IGameInputForceFeedbackEffect? effect);"),
            "IGameInputDevice.IsForceFeedbackMotorPoweredOn" => BoolMethod("bool IsForceFeedbackMotorPoweredOn(uint motorIndex);"),
            "IGameInputDevice.SetForceFeedbackMotorGain" => Method("void SetForceFeedbackMotorGain(uint motorIndex, float masterGain);"),
            "IGameInputDevice.SetRumbleState" => Method("void SetRumbleState(IntPtr parameters);"),
            "IGameInputDevice.DirectInputEscape" => Method("int DirectInputEscape(uint command, IntPtr bufferIn, uint bufferInSize, IntPtr bufferOut, uint bufferOutSize, out uint bufferOutSizeWritten);"),
            "IGameInputDevice.CreateInputMapper" => Method("int CreateInputMapper(out IGameInputMapper? inputMapper);"),
            "IGameInputDevice.GetExtraAxisCount" => Method("int GetExtraAxisCount(GameInputKind inputKind, out uint extraAxisCount);"),
            "IGameInputDevice.GetExtraButtonCount" => Method("int GetExtraButtonCount(GameInputKind inputKind, out uint extraButtonCount);"),
            "IGameInputDevice.GetExtraAxisIndexes" => Method("int GetExtraAxisIndexes(GameInputKind inputKind, uint extraAxisCount, [Out] byte[] extraAxisIndexes);"),
            "IGameInputDevice.GetExtraButtonIndexes" => Method("int GetExtraButtonIndexes(GameInputKind inputKind, uint extraButtonCount, [Out] byte[] extraButtonIndexes);"),
            "IGameInputDevice.CreateRawDeviceReport" => Method("int CreateRawDeviceReport(uint reportId, GameInputRawDeviceReportKind reportKind, out IGameInputRawDeviceReport? report);"),
            "IGameInputDevice.SendRawDeviceOutput" => Method("int SendRawDeviceOutput(IGameInputRawDeviceReport report);"),
            "IGameInputDispatcher.Dispatch" => BoolMethod("bool Dispatch(ulong quotaInMicroseconds);"),
            "IGameInputDispatcher.OpenWaitHandle" => Method("int OpenWaitHandle(out IntPtr waitHandle);"),
            "IGameInputForceFeedbackEffect.GetDevice" => Method("void GetDevice(out IGameInputDevice? device);"),
            "IGameInputForceFeedbackEffect.GetMotorIndex" => Method("uint GetMotorIndex();"),
            "IGameInputForceFeedbackEffect.GetGain" => Method("float GetGain();"),
            "IGameInputForceFeedbackEffect.SetGain" => Method("void SetGain(float gain);"),
            "IGameInputForceFeedbackEffect.GetParams" => Method("void GetParams(IntPtr parameters);"),
            "IGameInputForceFeedbackEffect.SetParams" => BoolMethod("bool SetParams(IntPtr parameters);"),
            "IGameInputForceFeedbackEffect.GetState" => Method("GameInputFeedbackEffectState GetState();"),
            "IGameInputForceFeedbackEffect.SetState" => Method("void SetState(GameInputFeedbackEffectState state);"),
            "IGameInputMapper.GetArcadeStickButtonMappingInfo" => BoolMethod("bool GetArcadeStickButtonMappingInfo(GameInputArcadeStickButtons buttonElement, IntPtr mapping);"),
            "IGameInputMapper.GetFlightStickAxisMappingInfo" => BoolMethod("bool GetFlightStickAxisMappingInfo(GameInputFlightStickAxes axisElement, IntPtr mapping);"),
            "IGameInputMapper.GetFlightStickButtonMappingInfo" => BoolMethod("bool GetFlightStickButtonMappingInfo(GameInputFlightStickButtons buttonElement, IntPtr mapping);"),
            "IGameInputMapper.GetGamepadAxisMappingInfo" => BoolMethod("bool GetGamepadAxisMappingInfo(GameInputGamepadAxes axisElement, IntPtr mapping);"),
            "IGameInputMapper.GetGamepadButtonMappingInfo" => BoolMethod("bool GetGamepadButtonMappingInfo(GameInputGamepadButtons buttonElement, IntPtr mapping);"),
            "IGameInputMapper.GetRacingWheelAxisMappingInfo" => BoolMethod("bool GetRacingWheelAxisMappingInfo(GameInputRacingWheelAxes axisElement, IntPtr mapping);"),
            "IGameInputMapper.GetRacingWheelButtonMappingInfo" => BoolMethod("bool GetRacingWheelButtonMappingInfo(GameInputRacingWheelButtons buttonElement, IntPtr mapping);"),
            "IGameInput.EnableBackgroundInput" => Method("void EnableBackgroundInput(byte enable);"),
            "IGameInputReading.GetSystemButtonState" => BoolMethod("bool GetSystemButtonState(out GameInputSystemButtons buttons);"),
            "IGameInputReading.GetTouchContactCount" => Method("uint GetTouchContactCount(uint surfaceIndex);"),
            "IGameInputReading.GetTouchSurfaceState" => Method("uint GetTouchSurfaceState(uint surfaceIndex, uint contactArrayCount, IntPtr contactArray);"),
            "IGameInputDevice.GetSupportedLightingGroupSize" => Method("uint GetSupportedLightingGroupSize(GameInputLightingGroups group);"),
            "IGameInputDevice.GetDisplayName" => Method("uint GetDisplayName(uint bufferByteCount, IntPtr buffer);"),
            "IGameInputDevice.GetPnpPath" => Method("uint GetPnpPath(uint bufferByteCount, IntPtr buffer);"),
            "IGameInputDevice.GetXInputDeviceIndex" => BoolMethod("bool GetXInputDeviceIndex(out uint index);"),
            "IGameInputDevice.IsConnected" => BoolMethod("bool IsConnected();"),
            "IGameInputDevice.GetRawDeviceFeature" => Method("int GetRawDeviceFeature(uint reportId, out IGameInputRawDeviceReport? report);"),
            "IGameInputDevice.SetRawDeviceFeature" => Method("int SetRawDeviceFeature(IGameInputRawDeviceReport report);"),
            "IGameInputDevice.SetLightingColor" => Method("void SetLightingColor(GameInputColor color, GameInputLightingGroups group, uint groupOrderIndex);"),
            "IGameInputDevice.ApplyLightingColors" => Method("void ApplyLightingColors();"),
            "IGameInputDevice.ApplyLightingSystemDefault" => Method("void ApplyLightingSystemDefault();"),
            "IGameInputDevice.GetTouchSurfaceCount" => Method("uint GetTouchSurfaceCount();"),
            "IGameInputDevice.GetTouchSurfaceInfo" => Method("int GetTouchSurfaceInfo(uint surfaceIndex, out GameInputTouchSurfaceInfo info);"),
            "IGameInputDevice.GetVendorId" => Method("ushort GetVendorId();"),
            "IGameInputDevice.GetProductId" => Method("ushort GetProductId();"),
            "IGameInputDevice.GetRevisionNumber" => Method("ushort GetRevisionNumber();"),
            "IGameInputDevice.GetDeviceFamily" => Method("GameInputDeviceFamily GetDeviceFamily();"),
            "IGameInputDevice.GetSupportedInput" => Method("GameInputKind GetSupportedInput();"),
            "IGameInputDevice.GetSupportedRumbleMotors" => Method("GameInputRumbleMotors GetSupportedRumbleMotors();"),
            "IGameInputDevice.GetSupportedSystemButtons" => Method("GameInputSystemButtons GetSupportedSystemButtons();"),
            "IGameInputDevice.GetSupportedLightingGroups" => Method("GameInputLightingGroups GetSupportedLightingGroups();"),
            "IGameInputDevice.GetUsage" => Method("void GetUsage(out GameInputUsage usage);"),
            "IGameInputDevice.GetHardwareVersion" => Method("void GetHardwareVersion(out GameInputVersion version);"),
            "IGameInputDevice.GetFirmwareVersion" => Method("void GetFirmwareVersion(out GameInputVersion version);"),
            "IGameInputDevice.GetDeviceId" => Method("void GetDeviceId(out AppLocalDeviceId deviceId);"),
            "IGameInputDevice.GetDeviceRootId" => Method("void GetDeviceRootId(out AppLocalDeviceId deviceRootId);"),
            "IGameInputDevice.GetContainerId" => Method("void GetContainerId(out Guid containerId);"),
            "IGameInputDevice.GetKeyboardInfo" => BoolMethod("bool GetKeyboardInfo(out GameInputKeyboardInfo info);"),
            "IGameInputDevice.GetMouseInfo" => BoolMethod("bool GetMouseInfo(out GameInputMouseInfo info);"),
            "IGameInputDevice.GetSensorsInfo" => BoolMethod("bool GetSensorsInfo(out GameInputSensorsInfo info);"),
            "IGameInputDevice.GetArcadeStickInfo" => BoolMethod("bool GetArcadeStickInfo(out GameInputArcadeStickInfo info);"),
            "IGameInputDevice.GetFlightStickInfo" => BoolMethod("bool GetFlightStickInfo(out GameInputFlightStickInfo info);"),
            "IGameInputDevice.GetGamepadInfo" => BoolMethod("bool GetGamepadInfo(out GameInputGamepadInfo info);"),
            "IGameInputDevice.GetRacingWheelInfo" => BoolMethod("bool GetRacingWheelInfo(out GameInputRacingWheelInfo info);"),
            "IGameInputDevice.GetControllerAxisCount" => Method("uint GetControllerAxisCount();"),
            "IGameInputDevice.GetControllerAxisLabels" => Method("uint GetControllerAxisLabels(uint count, IntPtr buffer);"),
            "IGameInputDevice.GetControllerButtonCount" => Method("uint GetControllerButtonCount();"),
            "IGameInputDevice.GetControllerButtonLabels" => Method("uint GetControllerButtonLabels(uint count, IntPtr buffer);"),
            "IGameInputDevice.GetControllerSwitchCount" => Method("uint GetControllerSwitchCount();"),
            "IGameInputDevice.GetControllerSwitchInfo" => Method("uint GetControllerSwitchInfo(uint count, IntPtr buffer);"),
            "IGameInputDevice.GetForceFeedbackMotorCount" => Method("uint GetForceFeedbackMotorCount();"),
            "IGameInputDevice.GetForceFeedbackMotorInfo" => Method("uint GetForceFeedbackMotorInfo(uint count, IntPtr buffer);"),
            "IGameInputDevice.GetInputReportCount" => Method("uint GetInputReportCount();"),
            "IGameInputDevice.GetInputReportInfo" => Method("uint GetInputReportInfo(uint count, IntPtr buffer);"),
            "IGameInputDevice.GetOutputReportCount" => Method("uint GetOutputReportCount();"),
            "IGameInputDevice.GetOutputReportInfo" => Method("uint GetOutputReportInfo(uint count, IntPtr buffer);"),
            "IGameInputDevice.GetFeatureReportCount" => Method("uint GetFeatureReportCount();"),
            "IGameInputDevice.GetFeatureReportInfo" => Method("uint GetFeatureReportInfo(uint count, IntPtr buffer);"),
            "IGameInputAutomation.AddDevice" => Method("int AddDevice(GameInputKind supportedInput, out AppLocalDeviceId deviceId);"),
            "IGameInputAutomation.RemoveDevice" => Method("int RemoveDevice(ref AppLocalDeviceId deviceId);"),
            "IGameInputAutomation.InjectGamepadReading" => Method("int InjectGamepadReading(ref AppLocalDeviceId deviceId, IntPtr state);"),
            "IGameInputAutomation.InjectKeyboardReading" => Method("int InjectKeyboardReading(ref AppLocalDeviceId deviceId, uint keyCount, IntPtr keys);"),
            "IGameInputAutomation.InjectMouseReading" => Method("int InjectMouseReading(ref AppLocalDeviceId deviceId, IntPtr state);"),
            _ => throw new InvalidOperationException($"未支援的 COM 方法：{key}。")
        };
    }

    private static MethodDeclaration Method(string declaration)
    {
        return new MethodDeclaration(declaration, MarshalBoolReturn: false);
    }

    private static MethodDeclaration BoolMethod(string declaration)
    {
        return new MethodDeclaration(declaration, MarshalBoolReturn: true);
    }

    private static void TrimLastBlankLine(StringBuilder builder)
    {
        string blankLine = Environment.NewLine + Environment.NewLine;
        string value = builder.ToString();
        if (value.EndsWith(blankLine, StringComparison.Ordinal))
        {
            builder.Length -= Environment.NewLine.Length;
        }
    }

    [GeneratedRegex(@"^(?<type>.+?)\s+(?<name>\w+)\[(?<size>\w+)\]$")]
    private static partial Regex NativeArrayMemberRegex();

    [GeneratedRegex(@"^(?<type>.+?)\s+(?<name>\w+)$")]
    private static partial Regex NativeFieldMemberRegex();

    [GeneratedRegex(@"^_\w+(?:_\w+)*_(?:\([^)]*\))?\s+")]
    private static partial Regex LeadingAnnotationRegex();
}

internal sealed record NativeMember(string NativeType, string Name, string? ArraySize);

internal sealed record MethodDeclaration(string Declaration, bool MarshalBoolReturn);

internal enum VtableParamKind
{
    Value,
    InterfaceIn,
    InterfaceOut,
    RefStruct,
    OutStruct,
    StringParam
}

internal sealed record VtableParamPlan(
    VtableParamKind Kind,
    string ParamName,
    string VtableType,
    string WrapperParamText,
    string CallArgExpr,
    bool NeedsFixed,
    string? FixedPointerType,
    bool FixedSourceIsRef,
    string? InterfaceTypeName);

internal static partial class VtableParameterParser
{
    public static List<VtableParamPlan> Parse(string parametersText)
    {
        List<VtableParamPlan> plans = [];
        foreach (string raw in DeclarationInfo.SplitParameters(parametersText))
        {
            string trimmed = raw.Trim();
            if (trimmed.Length > 0)
            {
                plans.Add(ParseOne(trimmed));
            }
        }

        return plans;
    }

    private static VtableParamPlan ParseOne(string trimmed)
    {
        List<string> attributes = [.. AttributeRegex().Matches(trimmed).Select(m => m.Value)];
        string withoutAttributes = AttributeRegex().Replace(trimmed, string.Empty).Trim();

        string modifier = string.Empty;
        if (withoutAttributes.StartsWith("out ", StringComparison.Ordinal))
        {
            modifier = "out";
            withoutAttributes = withoutAttributes["out ".Length..].Trim();
        }
        else if (withoutAttributes.StartsWith("ref ", StringComparison.Ordinal))
        {
            modifier = "ref";
            withoutAttributes = withoutAttributes["ref ".Length..].Trim();
        }

        int lastSpace = withoutAttributes.LastIndexOf(' ');
        string type = withoutAttributes[..lastSpace].Trim();
        string name = withoutAttributes[(lastSpace + 1)..].Trim();

        bool hasFunctionPtrAttribute = attributes.Any(a => a.Contains("FunctionPtr", StringComparison.Ordinal));
        bool hasOutArrayAttribute = attributes.Any(a => a.Contains("Out", StringComparison.Ordinal));
        bool isStringType = type == "string";
        bool isArrayType = type.EndsWith("[]", StringComparison.Ordinal);
        bool isInterfaceType = type.TrimEnd('?').StartsWith("IGameInput", StringComparison.Ordinal);
        bool isNullable = type.EndsWith('?');
        string bareType = type.TrimEnd('?');

        if (isInterfaceType)
        {
            if (modifier == "out")
            {
                return new VtableParamPlan(
                    VtableParamKind.InterfaceOut,
                    name,
                    "void**",
                    $"out {type} {name}",
                    $"&{name}Raw",
                    NeedsFixed: false,
                    FixedPointerType: null,
                    FixedSourceIsRef: false,
                    bareType);
            }

            string callArg = isNullable ? $"{name}?.Pointer ?? IntPtr.Zero" : $"{name}.Pointer";
            return new VtableParamPlan(
                VtableParamKind.InterfaceIn,
                name,
                "IntPtr",
                $"{type} {name}",
                callArg,
                NeedsFixed: false,
                FixedPointerType: null,
                FixedSourceIsRef: false,
                InterfaceTypeName: null);
        }

        if (isStringType)
        {
            return new VtableParamPlan(
                VtableParamKind.StringParam,
                name,
                "IntPtr",
                $"string {name}",
                $"(IntPtr){name}Ptr",
                NeedsFixed: true,
                FixedPointerType: "char",
                FixedSourceIsRef: false,
                InterfaceTypeName: null);
        }

        if (hasFunctionPtrAttribute || (isArrayType && hasOutArrayAttribute))
        {
            return new VtableParamPlan(
                VtableParamKind.Value,
                name,
                "IntPtr",
                $"IntPtr {name}",
                name,
                NeedsFixed: false,
                FixedPointerType: null,
                FixedSourceIsRef: false,
                InterfaceTypeName: null);
        }

        if (modifier is "out" or "ref")
        {
            return new VtableParamPlan(
                modifier == "ref" ? VtableParamKind.RefStruct : VtableParamKind.OutStruct,
                name,
                $"{type}*",
                $"{modifier} {type} {name}",
                $"{name}Ptr",
                NeedsFixed: true,
                FixedPointerType: type,
                FixedSourceIsRef: true,
                InterfaceTypeName: null);
        }

        return new VtableParamPlan(
            VtableParamKind.Value,
            name,
            type,
            $"{type} {name}",
            name,
            NeedsFixed: false,
            FixedPointerType: null,
            FixedSourceIsRef: false,
            InterfaceTypeName: null);
    }

    [GeneratedRegex(@"\[[^\]]+\]")]
    private static partial Regex AttributeRegex();
}

internal sealed partial record VtableMethodPlan(
    string MethodName,
    string OriginalDeclaration,
    string VtableReturnType,
    string WrapperReturnType,
    bool MarshalBoolReturn,
    IReadOnlyList<VtableParamPlan> Parameters)
{
    public static VtableMethodPlan Create(string methodName, MethodDeclaration method)
    {
        string normalized = method.Declaration.Trim().TrimEnd(';');
        Match match = ShapeRegex().Match(normalized);
        if (!match.Success)
        {
            throw new InvalidOperationException($"無法解析 COM 方法簽章以產生 vtable 投影：{method.Declaration}");
        }

        string returnType = match.Groups["return"].Value;
        List<VtableParamPlan> parameters = VtableParameterParser.Parse(match.Groups["parameters"].Value);
        string vtableReturnType = method.MarshalBoolReturn ? "byte" : returnType;

        List<VtableParamPlan> fixedParams = [.. parameters.Where(p => p.NeedsFixed)];
        if (fixedParams.Count > 1)
        {
            throw new InvalidOperationException($"vtable 投影僅支援每個方法最多一個需要 fixed 的參數：{method.Declaration}");
        }

        return new VtableMethodPlan(methodName, method.Declaration, vtableReturnType, returnType, method.MarshalBoolReturn, parameters);
    }

    public IEnumerable<string> RenderBody()
    {
        List<VtableParamPlan> interfaceOuts = [.. Parameters.Where(p => p.Kind == VtableParamKind.InterfaceOut)];
        VtableParamPlan? fixedParam = Parameters.FirstOrDefault(p => p.NeedsFixed);
        bool hasReturn = WrapperReturnType != "void";
        string callArgs = string.Join(", ", new[] { "Pointer" }.Concat(Parameters.Select(p => p.CallArgExpr)));
        string callExpr = MarshalBoolReturn
            ? $"Vtbl->{MethodName}({callArgs}) != 0"
            : $"Vtbl->{MethodName}({callArgs})";

        foreach (VtableParamPlan output in interfaceOuts)
        {
            yield return $"void* {output.ParamName}Raw = null;";
        }

        if (fixedParam is null)
        {
            if (interfaceOuts.Count == 0)
            {
                yield return hasReturn ? $"return {callExpr};" : $"{callExpr};";
                yield break;
            }

            yield return hasReturn ? $"{WrapperReturnType} result = {callExpr};" : $"{callExpr};";
        }
        else
        {
            if (hasReturn && interfaceOuts.Count > 0)
            {
                yield return $"{WrapperReturnType} result;";
            }

            string fixedSource = fixedParam.FixedSourceIsRef ? $"&{fixedParam.ParamName}" : fixedParam.ParamName;
            yield return $"fixed ({fixedParam.FixedPointerType}* {fixedParam.ParamName}Ptr = {fixedSource})";
            yield return "{";
            if (interfaceOuts.Count == 0)
            {
                yield return hasReturn ? $"    return {callExpr};" : $"    {callExpr};";
            }
            else
            {
                yield return hasReturn ? $"    result = {callExpr};" : $"    {callExpr};";
            }

            yield return "}";
        }

        foreach (VtableParamPlan output in interfaceOuts)
        {
            yield return $"{output.ParamName} = {output.ParamName}Raw == null ? null : new {output.InterfaceTypeName}((IntPtr){output.ParamName}Raw);";
        }

        if (hasReturn && interfaceOuts.Count > 0)
        {
            yield return "return result;";
        }
    }

    [GeneratedRegex(@"^(?<return>[^\s]+)\s+(?<name>\w+)\((?<parameters>.*)\)$")]
    private static partial Regex ShapeRegex();
}

internal sealed partial record DeclarationInfo(string ReturnType, IReadOnlyList<string> Parameters)
{
    private static readonly string[] s_delegatePrefixes = ["public delegate ", "internal delegate "];

    public bool HasReturn => ReturnType != "void";

    public static DeclarationInfo Parse(string declaration)
    {
        string normalized = declaration.Trim().TrimEnd(';');
        foreach (string prefix in s_delegatePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.Ordinal))
            {
                normalized = normalized[prefix.Length..];
                break;
            }
        }

        Match match = DeclarationRegex().Match(normalized);
        if (!match.Success)
        {
            throw new InvalidOperationException($"無法解析 C# 宣告以產生 XML 文件：{declaration}");
        }

        return new DeclarationInfo(
            match.Groups["return"].Value,
            ParseParameters(match.Groups["parameters"].Value));
    }

    private static List<string> ParseParameters(string parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return [];
        }

        List<string> names = [];
        foreach (string rawParameter in SplitParameters(parameters))
        {
            string parameter = ParameterAttributeRegex().Replace(rawParameter, string.Empty).Trim();
            string[] parts = parameter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            names.Add(parts[^1].TrimEnd('?'));
        }

        return names;
    }

    internal static List<string> SplitParameters(string parameters)
    {
        List<string> values = [];
        StringBuilder current = new();
        int attributeDepth = 0;

        foreach (char character in parameters)
        {
            if (character == '[')
            {
                attributeDepth++;
            }
            else if (character == ']')
            {
                attributeDepth--;
            }

            if (character == ',' && attributeDepth == 0)
            {
                values.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(character);
        }

        values.Add(current.ToString());
        return values;
    }

    [GeneratedRegex(@"^(?<return>[^\s]+)\s+(?<name>\w+)\((?<parameters>.*)\)$")]
    private static partial Regex DeclarationRegex();

    [GeneratedRegex(@"\[[^\]]+\]\s*")]
    private static partial Regex ParameterAttributeRegex();
}

internal sealed record EnumDefinition(string Name, bool IsFlags, IReadOnlyList<EnumMemberDefinition> Members);

internal sealed record EnumMemberDefinition(string Name, long Value);

internal sealed record StructDefinition(string Name, IReadOnlyList<string> Members);

internal sealed record CallbackDefinition(string Name, IReadOnlyList<string> Parameters);

internal sealed record InterfaceDefinition(string Name, string Iid, IReadOnlyList<InterfaceMethodDefinition> Methods);

internal sealed record InterfaceMethodDefinition(string Name, string Signature);

internal sealed record HResultDefinition(string Name, string Value);

internal sealed record ConstantDefinition(string Name, string Value, string Type);

internal sealed record FunctionDefinition(string Name, string Parameters, bool IsInline);

internal sealed record AbiManifest(
    int ApiVersion,
    IReadOnlyList<EnumDefinition> Enums,
    IReadOnlyList<StructDefinition> Structs,
    IReadOnlyList<CallbackDefinition> Callbacks,
    IReadOnlyList<InterfaceDefinition> Interfaces,
    IReadOnlyList<HResultDefinition> HResults,
    IReadOnlyList<ConstantDefinition> Constants,
    IReadOnlyList<FunctionDefinition> Functions);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AbiManifest))]
internal sealed partial class ManifestJsonContext : JsonSerializerContext
{
}
