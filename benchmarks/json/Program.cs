using System.Text.Json;
using System.Text.Json.Serialization;

var records = new List<Record>();
for (var id = 0; id < 100_000; id++) { records.Add(new Record(id, $"record {id}", id / 4.0, ["a", $"b{id % 7}"])); }
var text = JsonSerializer.Serialize(new Dataset(records), Context.Default.Dataset);
var back = JsonSerializer.Deserialize(text, Context.Default.Dataset)!;
long total = 0;
foreach (var record in back.Records) { total += record.Id + record.Tags.Length; }
Console.WriteLine($"{back.Records.Count} records, checksum {total}");

record Record([property: JsonPropertyName("id")] int Id, [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("score")] double Score, [property: JsonPropertyName("tags")] string[] Tags);
record Dataset([property: JsonPropertyName("records")] List<Record> Records);

[JsonSerializable(typeof(Dataset))]
partial class Context : JsonSerializerContext;
