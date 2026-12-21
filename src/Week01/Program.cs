// Semana 1: primeras llamadas a un LLM desde .NET.
// 1) Streaming: el modelo responde token a token.
// 2) Function calling: el modelo pide ejecutar una función nuestra antes de responder.
//
// Uso:
//   dotnet run -- [ruta_csv] [n_gastos] [promptVersion]
// Por defecto usa data/sample/gastos_ficticios.csv y 5 gastos.

using System.ClientModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// Proveedor configurable por variables de entorno (cualquier API compatible con OpenAI):
//   LLM_BASE_URL  -> p. ej. http://localhost:11434/v1 (Ollama) o el endpoint v1 de Microsoft Foundry.
//                    Vacío = API oficial de OpenAI.
//   MODEL         -> nombre del modelo en ese proveedor.
var baseUrl = Environment.GetEnvironmentVariable("LLM_BASE_URL") ?? "http://localhost:11434";
var model = Environment.GetEnvironmentVariable("MODEL")
    ?? throw new InvalidOperationException("Falta la variable de entorno MODEL.");
var enableSensitiveData = Environment.GetEnvironmentVariable("TRACE_CONTENT") == "1";
var traceConsole = Environment.GetEnvironmentVariable("TRACE_CONSOLE") == "1"; 
var csvPath = args.Length > 0 ? args[0] : FindSampleCsv();
var maxGastos = args.Length > 1 ? int.Parse(args[1]) : 20;

var client = CreateChatClient(baseUrl, model, enableSensitiveData);

var gastos = LeerGastos(csvPath).Take(maxGastos).ToList();
var promptVersion = args.Length > 2 ? Enum.Parse<Prompt>(args[2], ignoreCase: true) : Prompt.V0Base;
var systemPrompt = GetSystemPrompt(promptVersion);

Console.WriteLine($"Modelo: {model} | Prompt: {promptVersion} | {gastos.Count} gastos de {csvPath}\n");

// crear el tracer provider, permitiendo observabilidad
var builder = Sdk.CreateTracerProviderBuilder()
    .ConfigureResource(r => r.AddService("categorizador-gastos"))
    .AddSource("Categorizador") // escucha los spans que produce esa fuente, fuente que se añade en CreateChatClient
    .AddSource("Categorizador.Negocio")
    .AddOtlpExporter(); // allow exporting data to the aspire panel para mejor visualizacion

if (traceConsole)
{
    builder.AddConsoleExporter();   // imprimir trazas en la consola también
}

using var tracerProvider = builder.Build();

// ---------- 1) Streaming ----------
// Console.WriteLine("== 1) Streaming ==");
// var resumenPrompt = "Resume en 3 frases en qué se gasta el dinero esta persona:\n"
//     + string.Join("\n", gastos.Select(g => $"- {g.Descripcion}: {g.Importe:0.00} EUR"));

// // Initialize conversation with a system message
// List<ChatMessage> conversation = new()
// {
//     new(ChatRole.System, "Eres un asistente de finanzas personales. Responde siempre en español. Tu rol es responder preguntas relacionadas con gastos y finanzas. No puedes inventar nada."),
//     new ChatMessage(ChatRole.User, resumenPrompt)
// };

// var updates = new List<ChatResponseUpdate>();
// await foreach (var update in client.GetStreamingResponseAsync(conversation))
// {
//     Console.Write(update.Text);
//     updates.Add(update);
// }
// conversation.AddMessages(updates); 
// Console.WriteLine("\n");

// // Intereactive streaming part
// while(true)
// {
//     Console.Write("Tu: ");
//     var question = Console.ReadLine();
//     if (string.IsNullOrWhiteSpace(question)) continue;
//     if (question.Trim().Equals("salir", StringComparison.OrdinalIgnoreCase)) break;

//     conversation.Add(new ChatMessage(ChatRole.User, question));
//     Console.Write("Modelo: ");
//     await foreach (var update in client.GetStreamingResponseAsync(conversation))
//     {
//         Console.Write(update.Text);
//         updates.Add(update);
//     }
//     conversation.AddMessages(updates); 
//     Console.WriteLine("\n");
// }

// ---------- 2) Function calling ----------
Console.WriteLine("== 2) Function calling ==");
string[] categorias = ["Supermercado", "Restaurantes", "Transporte", "Vivienda", "Suministros",
                       "Salud", "Ocio", "Compras", "Educación", "Otros"];


var importe_es_alto = AIFunctionFactory.Create(
    ([Description("Importe del gasto en euros")] decimal importe) =>
    {
        Console.WriteLine($"[herramienta] importe_es_alto ({importe})");
        return Math.Abs(importe) > 100;
    },
    name: "importe_es_alto",
    description: "Recibe el importe de un gasto y responde si es “alto”, es decir, si supera 100 € en valor absoluto.");

var options = new ChatOptions
{
    Tools = [importe_es_alto]
};

//crear un fichero para alamcenar datos de cada corrida
using var csv = CreateFile(model, csvPath, promptVersion);

foreach (var gasto in gastos)
{
    var messages = new List<ChatMessage>();
    messages.Add(new ChatMessage(ChatRole.System, systemPrompt));
    messages.Add(new ChatMessage(ChatRole.User,
        $"Gasto: \"{gasto.Descripcion}\", importe {gasto.Importe:0.00} EUR"));

    //Envolver cada gasto. Dentro del foreach, al principio, antes de la llamada al modelo:
    using var actividad = fuente.StartActivity($"categorizar {gasto.Descripcion}");

    //using stopwatch para medir el tiempo de respuesta del modelo
    var sw = Stopwatch.StartNew();
    var response = await client.GetResponseAsync<AnlysisCategorias>(messages, options);
    sw.Stop();
    var r = response.Result;

    // datos de negocio en el span raíz
    actividad?.SetTag("gasto.descripcion", gasto.Descripcion);
    actividad?.SetTag("gasto.importe", gasto.Importe);
    actividad?.SetTag("gasto.categoria", r.Categoria.ToString());
    if (gasto.CategoriaEsperada is not null)
    {
        actividad?.SetTag("gasto.categoria_esperada", gasto.CategoriaEsperada);
        actividad?.SetTag("gasto.correcto", r.Categoria.ToString() == gasto.CategoriaEsperada);
    }
    //validamos que la confianza sea valida entre 0 y 1
    bool confianzaValida = r.ScoreConfianza is >= 0 and <= 1;
    Console.WriteLine($"{gasto.Descripcion,-40} / ${gasto.Importe,-20}-> {r.Categoria,-14} ({r.ScoreConfianza:0.00})");
    //"Descripcion;Importe;Categoria;Confianza;Modelo;TokensIn;TokensOut;Ms"
    csv.WriteLine($"{gasto.Descripcion};{gasto.Importe.ToString(CultureInfo.InvariantCulture)};{r.Categoria};{r.ScoreConfianza};{confianzaValida};{model};{response.Usage?.InputTokenCount};{response.Usage?.OutputTokenCount};{sw.ElapsedMilliseconds};{promptVersion}");
}

// ---------- utilidades ----------
static IChatClient CreateChatClient(string baseUrl, string model, bool enableSensitiveData)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
    ArgumentException.ThrowIfNullOrWhiteSpace(model);

    IChatClient ollamaClient = new OllamaApiClient(
        new Uri(baseUrl), model);

    return new ChatClientBuilder(ollamaClient)
        //avoids the  model to be involved in an infite loop calling tools
        .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 5)
        .UseOpenTelemetry(sourceName: "Categorizador", configure: c => c.EnableSensitiveData = enableSensitiveData)
        .Build();
}

static IEnumerable<Gasto> LeerGastos(string path)
{
    // Formato típico de banco belga: separador ';', decimales con coma, fecha dd/MM/yyyy.
    var es = CultureInfo.GetCultureInfo("es-ES");
    foreach (var line in File.ReadLines(path).Skip(1))
    {
        if (string.IsNullOrWhiteSpace(line)) continue;
        var c = line.Split(';');
        yield return new Gasto(
            DateTime.ParseExact(c[0].Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture),
            c[1].Trim(),
            decimal.Parse(c[2].Trim(), es),
            c.Length > 3 ? c[3].Trim() : null);
    }
}

static string FindSampleCsv()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        var candidate = Path.Combine(dir.FullName, "data", "sample", "gastos_ficticios.csv");
        if (File.Exists(candidate)) return candidate;
        dir = dir.Parent;
    }
    throw new FileNotFoundException("No encuentro data/sample/gastos_ficticios.csv");
}


static StreamWriter CreateFile(string modelo, string csvPath, Prompt prompt)
{
    Directory.CreateDirectory("resultados");
    var dataset = Path.GetFileNameWithoutExtension(csvPath);
    var nombre = $"resultados/{DateTime.UtcNow:yyyy-MM-dd_HHmm}_{dataset}_{modelo.Replace(':', '-')}_{prompt}.csv";
    var csv = new StreamWriter(nombre);
    csv.WriteLine("Descripcion;Importe;Categoria;Confianza;ConfianzaValida;Modelo;TokensIn;TokensOut;Ms;Prompt");

    return csv;
}
static string GetSystemPrompt (Prompt prompt)
{
    var basePrompt = "Categorizas gastos bancarios. Estas son las categorias disponibles: Supermercado, Restaurantes, Transporte, Vivienda, Suministros, Salud, Ocio, Compras, Educación, Otros. " +
        "Responde solo con el nombre exacto de una categoría. " +
        "Las compras en tiendas de hogar, muebles o bricolaje (IKEA, por ejemplo) van a Vivienda si el importe es alto, y a Compras si no lo es. " +
        "Para saber si el importe es alto, utiliza la herramienta importe_es_alto. " +
        "La confianza es un número entre 0 y 1 con dos decimales, por ejemplo 0.85.";
    var definicionesPrompt = basePrompt +
        " Definición de cada categoría:" +
        " Supermercado: tiendas de alimentación y productos de uso diario, incluidas las cadenas de supermercados y los hipermercados." +
        " Restaurantes: restaurantes, cafés, bares, heladerías y comida rápida." +
        " Transporte: transporte público, trenes, autobuses, taxis y gasolineras." +
        " Vivienda: alquiler de la vivienda y compras importantes de muebles o equipamiento del hogar." +
        " Suministros: facturas de servicios del hogar: electricidad, gas, agua, internet y telefonía, incluidos servicios extra de esas compañías como garantías o mantenimiento." +
        " Salud: farmacias, médicos, hospitales y dentistas." +
        " Ocio: cine, parques de atracciones, piscinas, videojuegos y suscripciones de entretenimiento como música o vídeo." +
        " Compras: ropa, calzado, deporte, droguerías, electrónica y tiendas online de productos variados." +
        " Educación: escuelas, academias, cursos y matrículas." +
        " Otros: solo si el gasto no encaja en ninguna de las categorías anteriores, por ejemplo una transferencia a una persona.";

    var comerciosPrompt = basePrompt +
        " Comercios conocidos y su categoría:" +
        " Carrefour, Colruyt, Delhaize y Aldi son Supermercado." +
        " NMBS/SNCB, De Lijn y Total Energies son Transporte." +
        " Engie Electrabel y Proximus son Suministros." +
        " HUUR significa alquiler y es Vivienda. IKEA es Vivienda." +
        " Pizza Hut y Cafe Den Hoek son Restaurantes." +
        " APOTHEEK significa farmacia y es Salud." +
        " Bol.com y Decathlon son Compras." +
        " Kinepolis y Spotify son Ocio." +
        " Academie voor Muziek es Educación." +
        " Payconiq a una persona es Otros.";

    switch (prompt)
    {
        case Prompt.V0Base:
            return basePrompt;
        case Prompt.V1Definiciones:
            return definicionesPrompt;
        case Prompt.V2Comercios:
            return comerciosPrompt;
        default:
            throw new InvalidOperationException($"Versión de prompt no soportada: {prompt}");
    }
}

record Gasto(DateTime Fecha, string Descripcion, decimal Importe, string? CategoriaEsperada);

public enum Categorias
{
    Supermercado, Restaurantes, Transporte, Vivienda, Suministros,
    Salud, Ocio, Compras, Educación, Otros
}

record AnlysisCategorias(
    Categorias Categoria,
    [property: Description("Confianza en la categoría, entre 0 y 1, con dos decimales. Ejemplo: 0.85")]
    double ScoreConfianza
);

public enum Prompt
{
    V0Base,
    V1Definiciones,
    V2Comercios
}

