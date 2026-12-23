using Microsoft.Extensions.DependencyInjection;
using TableStorage;
using TableStorage.AotSample;
using TableStorage.Linq;

string connectionString = args.FirstOrDefault()
    ?? Environment.GetEnvironmentVariable("TABLESTORAGE_CONNECTIONSTRING")
    ?? "UseDevelopmentStorage=true";

ServiceCollection services = new();
services.AddSampleContext(connectionString, configureBlobs: x => x.Serializer = new AotJsonBlobSerializer(SampleJsonContext.Default));
using ServiceProvider provider = services.BuildServiceProvider();
SampleContext context = provider.GetRequiredService<SampleContext>();

string category = "aot-" + Guid.NewGuid().ToString("N");
int failures = 0;

await Run("Upsert entities", async () =>
{
    await context.Products.UpsertEntityAsync(new() { Category = category, Id = "1", Name = "Apple", Quantity = 5 });
    await context.Products.UpsertEntityAsync(new() { Category = category, Id = "2", Name = "Pear", Quantity = 15 });
    return true;
});

await Run("FindAsync", async () =>
{
    Product? product = await context.Products.FindAsync(category, "1");
    return product?.Name == "Apple";
});

await Run("Where with captured and static members", async () =>
{
    List<Product> products = await context.Products
        .Where(x => x.Category == category && x.Quantity > Limits.MinimumQuantity)
        .ToListAsync();

    return products is [{ Name: "Pear" }];
});

await Run("ExistsIn", async () =>
{
    List<Product> products = await context.Products
        .Where(x => x.Category == category)
        .ExistsIn(x => x.Id, ["1", "2"])
        .ToListAsync();

    return products.Count is 2;
});

await Run("SelectFields", async () =>
{
    List<Product> products = await context.Products
        .Where(x => x.Category == category)
        .SelectFields(x => x.Name)
        .ToListAsync();

    return products.Count is 2 && products.All(x => x.Name is not null && x.Quantity is 0);
});

await Run("Blob upsert and get", async () =>
{
    await context.Notes.UpsertEntityAsync(new() { Folder = category, Name = "readme", Text = "Hello AOT", Version = 1 });
    await context.Notes.UpsertEntityAsync(new() { Folder = category, Name = "todo", Text = "Ship it", Version = 2 });

    Note? note = await context.Notes.GetEntityOrDefaultAsync(category, "readme");
    return note is { Text: "Hello AOT", Version: 1 };
});

await Run("Blob query by partition", async () =>
{
    List<Note> notes = await context.Notes
        .Where(x => x.Folder == category)
        .ToListAsync();

    return notes.Count is 2;
});

await Run("Blob query by partition and row", async () =>
{
    List<Note> notes = await context.Notes
        .Where(x => x.Folder == category && x.Name == "todo")
        .ToListAsync();

    return notes is [{ Version: 2 }];
});

await Run("Delete entities", async () =>
{
    await context.Products.Where(x => x.Category == category).BatchDeleteAsync();
    await context.Notes.DeleteAllEntitiesAsync(category);
    return await context.Products.FindAsync(category, "1") is null
        && await context.Notes.GetEntityOrDefaultAsync(category, "readme") is null;
});

await Run("Polymorphic add, get and OfType", async () =>
{
    await context.Contacts.AddEntityAsync(new SampleCustomer { PartitionKey = category, RowKey = "cust-1", Name = "Ada" });
    await context.Contacts.AddEntityAsync(new SampleSupplier { PartitionKey = category, RowKey = "sup-1", Company = "Acme" });

    SampleContact? customer = await context.Contacts.GetEntityOrDefaultAsync(category, "cust-1");
    SampleContact? supplier = await context.Contacts.GetEntityOrDefaultAsync(category, "sup-1");

    List<SampleCustomer> customers = await context.Contacts
        .OfType<SampleCustomer>()
        .Where(x => x.PartitionKey == category)
        .ToListAsync();

    List<SampleSupplier> suppliers = await context.Contacts
        .OfType<SampleSupplier>()
        .Where(x => x.PartitionKey == category)
        .ToListAsync();

    await context.Contacts.Where(x => x.PartitionKey == category).BatchDeleteAsync();

    return customer is SampleCustomer { Name: "Ada" }
        && supplier is SampleSupplier { Company: "Acme" }
        && customers is [{ Name: "Ada" }]
        && suppliers is [{ Company: "Acme" }]
        && await context.Contacts.GetEntityOrDefaultAsync(category, "cust-1") is null;
});

await Run("Polymorphic blob add, get and OfType", async () =>
{
    await context.Attachments.AddEntityAsync(new SampleFile { PartitionKey = category, RowKey = "file-1", FileName = "readme.txt" });
    await context.Attachments.AddEntityAsync(new SampleLink { PartitionKey = category, RowKey = "link-1", Url = "https://example.com" });

    SampleAttachment? file = await context.Attachments.GetEntityOrDefaultAsync(category, "file-1");
    SampleAttachment? link = await context.Attachments.GetEntityOrDefaultAsync(category, "link-1");

    List<SampleFile> files = await context.Attachments
        .OfType<SampleFile>()
        .Where(x => x.PartitionKey == category)
        .ToListAsync();

    await context.Attachments.Where(x => x.PartitionKey == category).BatchDeleteAsync();

    return file is SampleFile { FileName: "readme.txt" }
        && link is SampleLink { Url: "https://example.com" }
        && files is [{ FileName: "readme.txt" }]
        && await context.Attachments.GetEntityOrDefaultAsync(category, "file-1") is null;
});

Console.WriteLine(failures is 0 ? "All checks passed" : $"{failures} check(s) failed");
return failures is 0 ? 0 : 1;

async Task Run(string name, Func<Task<bool>> check)
{
    try
    {
        bool success = await check();
        Console.WriteLine($"{(success ? "PASS" : "FAIL")} {name}");

        if (!success)
        {
            failures++;
        }
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
        Console.WriteLine(string.Join(Environment.NewLine, (ex.StackTrace ?? "").Split(Environment.NewLine).Take(6)));
    }
}

internal static class Limits
{
    public static readonly int MinimumQuantity = 10;
}
