using System.Reflection;
using System.Text.RegularExpressions;
using EvitaDB.Client.DataTypes;
using EvitaDB.Client.Models;
using EvitaDB.Client.Models.Data;
using EvitaDB.Client.Models.ExtraResults;
using EvitaDB.Client.Models.Schemas;
using EvitaDB.QueryValidator.Serialization.Json;
using EvitaDB.QueryValidator.Serialization.Json.Binders;
using EvitaDB.QueryValidator.Serialization.Json.Converters;
using EvitaDB.QueryValidator.Serialization.Json.Resolvers;
using EvitaDB.QueryValidator.Serialization.Markdown;
using EvitaDB.QueryValidator.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Newtonsoft.Json;

namespace EvitaDB.QueryValidator;

public static partial class Program
{
    private const string QueryReplacementFileName = "evita-csharp-query-template.txt";
    private static readonly Regex TheQueryReplacement = QueryReplacementRegex();

    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        Converters =
        {
            new EntitySerializer(),
            new OrderedJsonSerializer(),
            new StripListSerializer(),
            new PaginatedListSerializer(),
            new DecimalConverter()
        },
        TypeNameHandling = TypeNameHandling.None,
        ContractResolver = new OrderPropertiesResolver(),
        DefaultValueHandling = DefaultValueHandling.Ignore,
        NullValueHandling = NullValueHandling.Ignore,
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
        MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
        Formatting = Formatting.Indented,
        SerializationBinder = new AllowedSerializationBinder(
            typeof(IEntityClassifier),
            typeof(IEntityClassifierWithParent),
            typeof(Hierarchy),
            typeof(LevelInfo),
            typeof(PaginatedList<>),
            typeof(StripList<>)
        )
    };

    /// <summary>
    /// Serializes with <see cref="JsonSettings"/> through <see cref="JavaStyleJsonTextWriter"/>, so the
    /// output matches the Jackson-formatted fixtures the evitaDB documentation tests compare against
    /// (`"key" : value`, with a space before the separator).
    /// </summary>
    private static string SerializeJson(object? value)
    {
        using StringWriter stringWriter = new(System.Globalization.CultureInfo.InvariantCulture);
        using (JavaStyleJsonTextWriter jsonWriter = new(stringWriter) { Formatting = JsonSettings.Formatting })
        {
            JsonSerializer.Create(JsonSettings).Serialize(jsonWriter, value);
        }
        return stringWriter.ToString();
    }

    /// <summary>
    /// Environment variable pointing at a template file to use instead of the embedded one. Only for trying out
    /// template changes against an already-built validator - normal runs use the embedded template.
    /// </summary>
    private const string TemplateOverrideVariable = "EVITA_QUERY_VALIDATOR_TEMPLATE";

    /// <summary>
    /// Reads the snippet template that this build was compiled with.
    ///
    /// The template is an embedded resource rather than a file, because it has to stay in lockstep with the
    /// binary: a snippet referencing a constraint or a `using` that the template does not declare simply fails
    /// to compile. It used to be downloaded from GitHub `master` into the temp folder and cached there forever,
    /// so a locally built validator kept using whatever template was cached first and template changes silently
    /// had no effect. Embedding also means the single-file published binary carries the template, so deploying
    /// the validator is a single-file copy.
    /// </summary>
    private static async Task<string[]> ReadQueryTemplateAsync()
    {
        string? overridePath = Environment.GetEnvironmentVariable(TemplateOverrideVariable);
        if (!string.IsNullOrEmpty(overridePath))
        {
            return await File.ReadAllLinesAsync(overridePath);
        }

        await using Stream? resource = typeof(Program).Assembly
            .GetManifestResourceStream(QueryReplacementFileName);
        if (resource is null)
        {
            throw new InvalidOperationException(
                $"Embedded query template `{QueryReplacementFileName}` is missing from the validator assembly.");
        }

        using StreamReader reader = new(resource);
        string content = await reader.ReadToEndAsync();
        return content.Split('\n').Select(theLine => theLine.TrimEnd('\r')).ToArray();
    }

    public static async Task Main(string[] args)
    {
        string queryCode = args.Length > 0 ? args[0] : throw new ArgumentException("Query code is required!");
        string host = args.Length > 1 ? args[1] : throw new ArgumentException("Host is required!");
        string outputFormat = args.Length > 2 ? args[2] : throw new ArgumentException("Output format is required!");
        string? sourceVariable = args.Length > 3 ? args[3] : null;

        string[] templateLines = await ReadQueryTemplateAsync();

        string code = string.Join('\n', templateLines
            .Select(theLine =>
            {
                Match queryReplacementMatcher = TheQueryReplacement.Match(theLine);
                string result = theLine;
                if (queryReplacementMatcher.Success)
                {
                    result = queryCode;
                }

                result = result.Replace("#HOST#", host);
                return result;
            }));

        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(code);

        string assemblyName = $"DynamicAssembly_{Guid.NewGuid()}.dll";
        string baseDir = AppContext.BaseDirectory;
        string runtimeDir = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
        MetadataReference[] references =
        {
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Private.CoreLib.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Console.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Collections.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Linq.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Globalization.dll")),
            MetadataReference.CreateFromFile(Path.Combine(baseDir, "Newtonsoft.Json.dll")),
            MetadataReference.CreateFromFile(Path.Combine(baseDir, "Google.Protobuf.dll")),
            MetadataReference.CreateFromFile(Path.Combine(baseDir, "Grpc.Net.Client.dll")),
            MetadataReference.CreateFromFile(Path.Combine(baseDir, "Grpc.Core.Api.dll")),
            MetadataReference.CreateFromFile(Path.Combine(baseDir, "EvitaDB.Client.dll"))
        };

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            syntaxTrees: new[] {syntaxTree},
            references: references,
            options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));

        using MemoryStream ms = new MemoryStream();
        EmitResult result = compilation.Emit(ms);

        if (!result.Success)
        {
            foreach (Diagnostic diagnostic in result.Diagnostics)
            {
                Console.WriteLine($"{diagnostic.Severity}: {diagnostic.GetMessage()}");
            }
        }
        else
        {
            ms.Seek(0, SeekOrigin.Begin);
            Assembly assembly = Assembly.Load(ms.ToArray());
            try
            {
                Type? snippetClass = assembly.GetType("DynamicClass");
                MethodInfo? method = snippetClass?.GetMethod("Run", BindingFlags.Static | BindingFlags.Public);
                
                var responseAndEntitySchema = await (Task<(EvitaResponse<ISealedEntity>? response, IEntitySchema entitySchema)>)
                    method?.Invoke(null, new object?[] {FindCatalogName(queryCode)})!;
                if (responseAndEntitySchema.response is not null)
                {
                    string serializedOutput;
                    switch (outputFormat)
                    {
                        case "md":
                            serializedOutput = MarkdownConverter.GenerateMarkDownTable(
                                responseAndEntitySchema.entitySchema,
                                responseAndEntitySchema.response.Query,
                                responseAndEntitySchema.response
                            );
                            break;
                        case "json" when sourceVariable is not null:
                        {
                            object? value =
                                ResponseSerializerUtils.ExtractValueFrom(responseAndEntitySchema.response,
                                    sourceVariable.Split('.'));
                            string stringSerialized = SerializeJson(value);
                            serializedOutput = WrapSerializedOutputInCodeBlock("json", stringSerialized);
                            break;
                        }
                        case "string":
                        {
                            object? theValue;
                            if (string.IsNullOrEmpty(sourceVariable))
                            {
                                theValue = responseAndEntitySchema.response;
                            }
                            else
                            {
                                theValue = ResponseSerializerUtils.ExtractValueFrom(
                                    responseAndEntitySchema.response,
                                    sourceVariable.Split('.'));
                            }

                            string json;
                            if (theValue is not null)
                            {
                                json = theValue is IPrettyPrintable pp ? pp.PrettyPrint() : theValue.ToString()!;
                            }
                            else
                            {
                                json = "";
                            }

                            serializedOutput = WrapSerializedOutputInCodeBlock("md", json);
                            break;
                        }
                        default:
                            throw new ArgumentException("Bad combination of output format and source variable!");
                    }

                    Console.WriteLine(serializedOutput);
                }
                else
                {
                    throw new ArgumentException("No data returned!");
                }
            }
            catch (TargetInvocationException ex)
            {
                Console.WriteLine($"Exception: {ex.InnerException}\n{ex.InnerException?.StackTrace}");
            }
        }
    }

    private static string FindCatalogName(string text)
    {
        int firstDoubleQuote = text.IndexOf('"');
        int secondDoubleQuote = text.IndexOf('"', firstDoubleQuote + 1);
        return text.Substring(firstDoubleQuote + 1, secondDoubleQuote - firstDoubleQuote - 1);
    }

    private static string WrapSerializedOutputInCodeBlock(string codeBlockLang, string serializedOutput)
    {
        return $"```{codeBlockLang}\n{serializedOutput}\n```";
    }

    [GeneratedRegex(@"^(\s*)#QUERY#.*$", RegexOptions.Singleline)]
    private static partial Regex QueryReplacementRegex();
}
