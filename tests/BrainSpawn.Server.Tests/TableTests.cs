using System.Globalization;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>What a model gets when it asks for something from a whole table.</summary>
public class TableTests(ITestOutputHelper output)
{
    static readonly Func<ValueTask> NoPause = () => ValueTask.CompletedTask;

    static Task<List<Table>> OfAsync(string text, string name = "file.csv") => Table.OfAsync(new("0", name, [text]), NoPause);
    static Task<List<Table>> SheetsAsync(params (string Name, string Text)[] sheets) => Table.OfAsync(new("0", "book.xlsx", [.. sheets.Select(s => s.Text)], Sheets: [.. sheets.Select(s => s.Name)]), NoPause);

    async Task<string> AskAsync(IReadOnlyList<Table> tables, object question, bool fails = false, string? said = null)
    {
        var asked = question as string ?? JsonSerializer.Serialize(question);
        var result = await TableTool.UseAsync(tables, said, asked, NoPause, default);
        output.WriteLine($"{asked}\n   => {result.Text.ReplaceLineEndings("\n      ")}");
        Assert.Equal(fails, result.Failed);
        return result.Text;
    }

    const string Sales = """
        Sales of the year 2026
        Date | Customer | Country | Amount | Paid
        2026-01-05 | Miller | Germany | 1,200.50 € | yes
        2026-01-19 | Rossi | Italy | 80.00 € | no
        2026-02-02 | Smith and Sons | Germany | 300.00 € | yes
        2026-02-20 | Dupont | France | 99.50 € | yes
        2026-03-03 | Miller | Germany | 20.00 € | no
         |  | Total | 1,700.00 €
        """;

    [Fact]
    public async Task Adds_counts_and_finds_with_conditions_and_groups()
    {
        var tables = await SheetsAsync(("Sales", Sales));
        var table = Assert.Single(tables);
        Assert.Equal(["Date", "Customer", "Country", "Amount", "Paid"], table.Columns.Select(c => c.Title));
        Assert.Equal([ColumnKind.Days, ColumnKind.Words, ColumnKind.Words, ColumnKind.Numbers, ColumnKind.Words], table.Columns.Select(c => c.Kind));

        Assert.Equal("Sum of Amount: 1700.00 € (from 5 rows)\n(A row with the total was left out.)", await AskAsync(tables, new { operation = "sum", column = "Amount" }));
        Assert.StartsWith("Sum of Amount where Country = Germany: 1520.50 € (from 3 rows)", await AskAsync(tables, new { operation = "sum", column = "Amount", where = "Country = Germany" }));
        Assert.StartsWith("Average of Amount where Country = germany and Paid = yes: 750.25 € (from 2 rows with a sum of 1500.50 €)", await AskAsync(tables, new { operation = "average", column = "amount", where = "Country = germany and Paid = yes" }));
        Assert.StartsWith("5 rows", await AskAsync(tables, new { operation = "count" }));
        Assert.StartsWith("2 rows", await AskAsync(tables, new { operation = "count", where = "Amount > 200" }));
        Assert.StartsWith("5 rows. 4 different values in Customer: Miller (2), ", await AskAsync(tables, new { operation = "count", column = "Customer" }));
        Assert.StartsWith("Sum of Amount where Date = January 2026: 1280.50 € (from 2 rows)", await AskAsync(tables, new { operation = "count", column = "Amount", where = "Date = January 2026" }));
        Assert.StartsWith("3 rows", await AskAsync(tables, new { operation = "count", where = "Country = Italy or Country = France or Amount >= 1,200.50" }));
        Assert.StartsWith("1 row", await AskAsync(tables, new { operation = "count", where = "Customer = Smith and Sons and Paid = yes" }));
        Assert.StartsWith("2 rows", await AskAsync(tables, new { operation = "count", where = "Amount between 80 and 100" }));
        Assert.StartsWith("2 rows", await AskAsync(tables, new { operation = "count", where = "Country in (Italy, 'France')" }));
        Assert.StartsWith("3 rows", await AskAsync(tables, new { operation = "count", where = "Country != 'Italy' and Amount < 1000" }));
        Assert.StartsWith("The largest single Amount is 1,200.50 €. Its row: Date: 2026-01-05 | Customer: Miller | Country: Germany | Amount: 1,200.50 € | Paid: yes\nAfter it: Date: 2026-02-02", await AskAsync(tables, new { operation = "largest", column = "Amount" }));
        Assert.Contains("is 20.00 €", await AskAsync(tables, new { operation = "smallest" })); // there is only one column with numbers
        Assert.StartsWith("Sum of Amount for each Country, the largest first:\nGermany: 1520.50 €\nFrance: 99.50 €\nItaly: 80.00 €\n(", await AskAsync(tables, new { operation = "sum", column = "Amount", group_by = "Country" }));
        Assert.StartsWith("Sum of Amount for each month of Date:\n2026-01: 1280.50 €\n2026-02: 399.50 €\n2026-03: 20.00 €", await AskAsync(tables, new { operation = "sum", column = "Amount", group_by = "month of Date" }));
        Assert.StartsWith("Median of Amount: 99.50 € (from 5 rows with a sum of 1700.00 €)", await AskAsync(tables, new { operation = "median", column = "Amount" }));
        Assert.StartsWith("Median of Amount for each Country, the largest first:\nGermany: 300.00 €\nFrance: 99.50 €", await AskAsync(tables, new { operation = "Median", column = "Amount", group_by = "Country" }));
        Assert.StartsWith("Median of Amount where Amount < 99: 50.00 €", await AskAsync(tables, new { operation = "median", column = "Amount", where = "Amount < 99" })); // of two, the one between them
        Assert.StartsWith("Rows for each weekday of Date:\nMonday: 3\nTuesday: 1\nFriday: 1", await AskAsync(tables, new { operation = "count", group_by = "weekday" }));
        Assert.StartsWith("4 different values in Customer, with how many rows have each: Miller (2), ", await AskAsync(tables, new { operation = "different values", column = "Customer" }));
        Assert.StartsWith("2 rows where Date = 2026-01:\nDate: 2026-01-05 | Customer: Miller", await AskAsync(tables, new { operation = "rows", where = "Date = 2026-01" }));
        foreach (var when in new[] { "Date = January 2026", "Date before 2026-02-01", "Date <= 2026-01-19", "Date = January", "Date < February 2026" }) Assert.StartsWith("2 rows", await AskAsync(tables, new { operation = "count", where = when }));
        foreach (var when in new[] { "Date > 2026-01", "Date after 2026-01-19", "Date >= February", "Date between 2026-02-02 and 2026-03-03" }) Assert.StartsWith("3 rows", await AskAsync(tables, new { operation = "count", where = when }));
        Assert.StartsWith("5 rows", await AskAsync(tables, new { operation = "count", where = "Date = 2026 Q1" }));
        Assert.StartsWith("The latest Date is 2026-03-03. Its row: ", await AskAsync(tables, new { operation = "largest", column = "Date" }));
    }

    /// <summary>What small models write, and what they are told when it cannot be done.</summary>
    [Fact]
    public async Task Takes_what_models_write_and_says_what_is_wrong_with_a_question()
    {
        var tables = await SheetsAsync(("Sales", Sales));
        Assert.StartsWith("Sum of Amount where Country = Germany: 1520.50 €", await AskAsync(tables, """{"table":"sales","operation":"SUM","column":"[amount]","where":{"Country":"Germany"},"group_by":""}"""));
        Assert.StartsWith("1 row", await AskAsync(tables, """{"operation":"count","column":null,"where":["Country = 'Germany'","Paid == \"no\""]}"""));
        Assert.StartsWith("3 rows", await AskAsync(tables, new { operation = "count", where = "WHERE `Country` LIKE '%germ%'" }));
        Assert.StartsWith("1 row", await AskAsync(tables, new { operation = "count", where = "Customer is Smith and Sons" }));
        var loose = await AskAsync(tables, new { operation = "count", where = "Customer = Smith" });
        Assert.True(loose.StartsWith("1 row", StringComparison.Ordinal) && loose.Contains("rows that contain it were taken"), loose);
        Assert.Equal("No row fits to: Country = Spain. Country has: Germany, Italy, France.", await AskAsync(tables, new { operation = "sum", column = "Amount", where = "Country = Spain" }));

        Assert.Equal("There is no column \"Price\". The columns are: Date, Customer, Country, Amount, Paid.", await AskAsync(tables, new { operation = "sum", column = "Price" }, fails: true));
        Assert.Contains("There are: sum, average", await AskAsync(tables, new { operation = "variance", column = "Amount" }, fails: true));
        Assert.Contains("Customer has no numbers. Columns with numbers: Amount.", await AskAsync(tables, new { operation = "sum", column = "Customer" }, fails: true));
        Assert.Contains("words, which are not larger", await AskAsync(tables, new { operation = "count", where = "Customer > 5" }, fails: true));
        Assert.Contains("is no condition. Write it like this: Date = 2026-01-05", await AskAsync(tables, new { operation = "count", where = "Germany" }, fails: true));
        Assert.Contains("is no date", await AskAsync(tables, new { operation = "count", where = "Date = yesterday" }, fails: true));
        Assert.Contains("Columns with dates: Date", await AskAsync(tables, new { operation = "count", group_by = "month of Customer" }, fails: true));
        Assert.StartsWith("Sum of Cost for each Month, the largest first:\nMay: 3", await AskAsync(await OfAsync("Month,Cost\nMay,1\nMay,2\nJune,2"), new { operation = "sum", column = "Cost", group_by = "month" }));
        foreach (var broken in new[] { "", "[]", "{", "3", "{\"operation\":5}" }) await AskAsync(tables, broken, fails: true);
    }

    /// <summary>"count" called as a tool, as Qwen3 0.6B did on 2026-12-28.</summary>
    [Fact]
    public async Task An_operation_called_as_a_tool_means_this_tool()
    {
        var tables = await SheetsAsync(("Sales", Sales));
        ToolInfo table = TableTool.For(tables)!, risky = new("write_file", "Write", "", "{}", Risky: true), own = new("count", "Count", "", "{}");
        var asked = 0;
        async Task<ToolStep> CallAsync(string name, string arguments, params ToolInfo[] given) => await Turn.UseAsync(TableTool.With(new OwnTools(TimeProvider.System), tables, null, NoPause), null, given, new HashSet<string>(), new(name, arguments), "",
            _ => { asked++; return Task.FromResult(true); }, _ => { }, default);
        var counted = await CallAsync("count", """{"column":"Customer"}""", table);
        Assert.False(counted.Failed, counted.Result);
        Assert.Equal((TableTool.Name, "Whole table"), (counted.Tool, counted.Title));
        Assert.StartsWith("5 rows. 4 different values in Customer", counted.Result);
        Assert.StartsWith("Sum of Amount: 1700.00 €", (await CallAsync("total", """{"operation":"","column":"Amount"}""", table)).Result);

        // Nothing else is taken for it, and nothing that was not given can be reached
        foreach (var (name, given) in new[] { ("count", new[] { risky }), ("count", []), ("delete_all", [table]), ("write_file", [table]), ("query_tables", [table]) }) Assert.StartsWith($"There is no tool named {name}.", (await CallAsync(name, "{}", given)).Result);
        foreach (var broken in new[] { "", "[]", "{" }) Assert.True((await CallAsync("count", broken, table)).Failed, broken);
        Assert.Equal("count", TableTool.Meaning(new("count", "{}"), [table, own]).Name); // there is a tool with this name
        Assert.Equal(0, asked);
    }

    /// <summary>Conditions that Qwen3 0.6B made up on 2026-12-28, and some that look like it and are right.</summary>
    [Fact]
    public async Task A_condition_that_cannot_be_meant_is_left_out()
    {
        var orders = await OfAsync("City,Product,Pieces,Amount\nRome,Chair,2,100\nRome,Shelf,3,300\nParis,Chair,4,150\nParis,Table,1,20\nOslo,Lamp,5,60");
        const string Note = "Left out, because the user did not ask for it: ";
        var most = await AskAsync(orders, new { operation = "sum", column = "Amount", where = "City = Paris" }, said: "Which city spent the most money?");
        Assert.StartsWith("Sum of Amount for each City, the largest first: Rome 400, Paris 170, Oslo 60", most);
        Assert.EndsWith($"({Note}City = Paris.)", most);
        var chairs = await AskAsync(orders, new { operation = "count", column = "Product", where = "City = Rome or Product = Shelf" }, said: "How many chairs were sold? One order can have several pieces.");
        Assert.StartsWith("2 rows where Product = Chair. Sum of Pieces: 6", chairs);
        Assert.Contains($"{Note}City = Rome, Product = Shelf.", chairs);
        Assert.StartsWith("The largest single Amount is 300.", await AskAsync(orders, new { operation = "largest", column = "Amount", where = "Country = Spain and Price > 100" }, said: "What was the largest order?"));
        Assert.Contains("There is no column \"Price", await AskAsync(orders, new { operation = "count", where = "Price > 100" }, fails: true, said: "How many orders were above 100?")); // meant: the model has to say with what

        // What the user has said stays, and so does what could be another word for it
        Assert.StartsWith("Sum of Amount where City = Rome and Product = Chair: 100", await AskAsync(orders, new { operation = "sum", column = "Amount", where = "City = Rome and Product = Shelf" }, said: "What did Rome pay for chairs?"));
        foreach (var said in new[] { "And how much was that in the capital of Italy?", null }) Assert.StartsWith("Sum of Amount where City = Rome: 400", await AskAsync(orders, new { operation = "sum", column = "Amount", where = "City = Rome" }, said: said));
        Assert.Contains("There is no column \"Country", await AskAsync(orders, new { operation = "count", where = "Country = Italy" }, fails: true, said: "How many orders came from Italy?"));
        Assert.StartsWith("Sum of Amount where City != Rome: 230", await AskAsync(orders, new { operation = "sum", column = "Amount", where = "City != Rome" }, said: "Which city comes after Rome?"));
    }

    /// <summary>What a question names and the model leaves out.</summary>
    [Fact]
    public async Task What_the_question_names_is_worked_out_too()
    {
        var tables = await SheetsAsync(("Sales", Sales));
        object sum = new { operation = "sum", column = "Amount" }, largest = new { operation = "largest", column = "Amount" }, count = new { operation = "count" };
        const string Germany = "Sum of Amount where Country = Germany: 1520.50 € (from 3 rows)\nFor all rows: 1700.00 € (from 5 rows)";
        Assert.StartsWith(Germany, await AskAsync(tables, sum, said: "How much did we sell in Germany?"));
        Assert.StartsWith(Germany, await AskAsync(tables, sum, said: "¿Cuánto vendimos en GERMANY?"));
        Assert.StartsWith("Sum of Amount where Customer = Miller and Country = Germany: 1220.50 € (from 2 rows)\nFor all rows: 1700.00 €", await AskAsync(tables, sum, said: "What did Miller in Germany pay?"));
        Assert.StartsWith("Sum of Amount where Country = Germany and Customer = Miller: 1220.50 € (from 2 rows)\nWithout that: 1520.50 € (from 3 rows)", await AskAsync(tables, new { operation = "sum", column = "Amount", where = "Country = Germany" }, said: "What did Miller in Germany pay?"));
        Assert.StartsWith("Sum of Amount where Country = Italy: 80.00 € (from 1 row)\nSum of Amount where Country = France: 99.50 € (from 1 row)\nFor all rows: 1700.00 €", await AskAsync(tables, sum, said: "Compare Italy with France"));
        Assert.StartsWith("1 row where Customer contains Smith\nFor all rows: 5 rows", await AskAsync(tables, count, said: "How often did Smith buy something?"));
        Assert.StartsWith("Sum of Amount for each Country, the largest first: Germany 1520.50 €, France 99.50 €, Italy 80.00 €\nThe largest single Amount is 1,200.50 €.", await AskAsync(tables, largest, said: "Which country bought the most?"));
        Assert.Contains("After it: ", (await AskAsync(tables, largest, said: "What was the largest sale, and which was the customer?")).Split("\nSum of Amount for each Customer")[0]); // the sale itself first
        Assert.StartsWith("Rows for each Country, the largest first: Germany 3, Italy 1, France 1\n5 rows", await AskAsync(tables, count, said: "Which country bought most often?"));
        Assert.StartsWith("Sum of Amount: 1700.00 € (from 5 rows)", await AskAsync(tables, new { operation = "count", column = "Amount" })); // nobody counts those
        Assert.StartsWith("5 rows. Sum of Amount: 1700.00 €", await AskAsync(tables, count, said: "What amount is that?"));
        Assert.StartsWith("Sum of Amount for each weekday of Date:\nMonday: ", await AskAsync(tables, new { operation = "sum", column = "Amount", group_by = "Date" }, said: "Which day of the week is the best?"));
        Assert.StartsWith("Sum of Amount for each month of Date:", await AskAsync(tables, new { operation = "sum", column = "Amount", group_by = "month of Date" }, said: "Per month, not per weekday"));
        foreach (var plain in new[] { "How much was sold altogether?", "Germ, Ital and Fran", "", new string('x', 5000) + " Germany", null }) Assert.StartsWith("Sum of Amount: 1700.00 € (from 5 rows)", await AskAsync(tables, sum, said: plain));
        foreach (var asked in new[] { "Amount where Country = Germany", "Country != Germany" }) // what the model has thought of stays as it is
            Assert.DoesNotContain("For all rows", await AskAsync(tables, new { operation = "sum", column = "Amount", where = asked.Replace("Amount where ", "") }, said: "And without Germany?"));

        var stock = await OfAsync("Item,Kind,State,Pieces\nBolt M4,Table,US,1\nBolt M5,Chair,no,2\nBattery,Table,US,4\nAnn,Chair,no,8\nAnna,Lamp,no,16\nNew York,Lamp,no,32\nYork,Lamp,US,64");
        foreach (var (said, right) in new[] { ("How many bolts?", "Item contains Bolt: 3 "), ("How many batteries?", "Item = Battery: 4 "), ("What about Anna?", "Item = Anna: 16 "), ("From New York?", "Item = New York: 32 "), ("From York?", "Item = York: 64 "),
            ("How many chairs?", "Kind = Chair: 10 "), ("How many are for the US?", "State = US: 69 "), ("How many Tables?", "Kind = Table: 5 ") })
            Assert.StartsWith("Sum of Pieces where " + right, await AskAsync(stock, new { operation = "sum", column = "Pieces" }, said: said));
        foreach (var said in new[] { "What is the total of this table?", "Is there no other? Tell us.", "How many pieces are there?" }) Assert.StartsWith("Sum of Pieces: 127 (from 7 rows)", await AskAsync(stock, new { operation = "sum", column = "Pieces" }, said: said));
    }

    [Theory]
    [InlineData("Name;Betrag\nA;1.234,50 €\nB;0,50 €\nC;-10,00 €", "1225.00 €")]
    [InlineData("Name;Betrag\nA;1.234\nB;2.000", "3234")] // both could be 1.234 as well, but where semicolons stand between the cells, a comma stands before decimals
    [InlineData("name,amount\nA,\"1,234.50\"\nB,0.50\nC,(10.00)", "1225.00")]
    [InlineData("name,amount\nA,\"$1,234\"\nB,$2", "1236 $")]
    [InlineData("name\tamount\nA\t1 234,5 kg\nB\t0,25 kg", "1234.75 kg")]
    [InlineData("name\tamount\nA\t1'000.50 CHF\nB\tCHF 2.25", "1002.75 CHF")]
    [InlineData("name,share\nA,12.5%\nB,7.5 %", "20.0%")]
    [InlineData("name,hours\nA,7:30\nB,8:45\nC,0:15:30", "16:30:30")]
    [InlineData("name,amount\nA,1e3\nB,2.5E-1", "1000.25")]
    [InlineData("name,amount\nA,\"12,34,567\"\nB,1.5", "1234568.5")]
    [InlineData("name,amount\nA,0.1\nB,0.2", "0.3")]
    [InlineData("name,amount\nA,5 EUR\nB,7 USD\nC,3 EUR", "8 EUR and 7 USD")]
    [InlineData("name,amount\nA,5 EUR\nB,7\nC,n/a\nD,1\nE,2\nF,3", "18 EUR")]
    public async Task Numbers_as_people_write_them(string text, string sum)
    {
        Assert.StartsWith($"Sum of {(await OfAsync(text))[0].Columns[1].Title}: {sum} (from", await AskAsync(await OfAsync(text), new { operation = "sum" }));
    }

    [Theory]
    [InlineData("01234", '.')] // codes, names, days and addresses are no numbers
    [InlineData("A12", '.')]
    [InlineData("SKU 12", '.')]
    [InlineData("25.12.2026", '.')]
    [InlineData("25.12.2026", ',')]
    [InlineData("12/25/2026", '.')]
    [InlineData("2026-12-25", '.')]
    [InlineData("192.168.0.1", '.')]
    [InlineData("1.2.3", '.')]
    [InlineData("1234 5678 9012 3456", '.')]
    [InlineData("0171 123456", '.')]
    [InlineData("7:30", '.')]
    [InlineData("12 of 15", '.')]
    [InlineData("-", '.')]
    [InlineData("", '.')]
    public void What_is_no_number(string text, char point) => Assert.False(Written.TryNumber(text, point, out var value, out var unit, out _), $"{value} {unit}");

    [Theory]
    [InlineData("2026-12-25", false, "2026-12-25 00:00")]
    [InlineData("2026-12-25T08:05:00Z", false, "2026-12-25 08:05")]
    [InlineData("25.12.2026", true, "2026-12-25 00:00")]
    [InlineData("5.1.26 14:30", false, "2026-01-05 14:30")]
    [InlineData("03/04/2026", true, "2026-03-04 00:00")]
    [InlineData("03/04/2026", false, "2026-04-03 00:00")]
    [InlineData("25 Dec 2026", false, "2026-12-25 00:00")]
    [InlineData("December 25, 2026", false, "2026-12-25 00:00")]
    [InlineData("2026/1/5 9:15 PM", false, "2026-01-05 21:15")]
    [InlineData("31.02.2026", false, null)]
    [InlineData("12/25/2026", false, null)]
    [InlineData("1.234", false, null)]
    [InlineData("12 34 56 78", false, null)]
    [InlineData("Decade 5, 2026", false, null)]
    public void Days_as_people_write_them(string text, bool monthFirst, string? day) =>
        Assert.Equal(day, Written.TryDay(text, monthFirst, out var found) ? found.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null);

    [Fact]
    public async Task Csv_files_with_everything_in_them()
    {
        var tables = await OfAsync("sep=;\r\n\"Product; size\";Note;Price\r\n\"Table \"\"Oslo\"\"\";\"two\r\nlines; and more\";1.200,00\r\n\r\nChair;;80,00\r\nTotal Cereal;a name;3,50\r\n");
        Assert.Equal(["Product; size", "Note", "Price"], tables[0].Columns.Select(c => c.Title));
        Assert.Equal((3, "Table \"Oslo\"", "two lines; and more"), (tables[0].Count, tables[0][0, 0], tables[0][0, 1]));
        Assert.StartsWith("Sum of Price: 1283.50 (from 3 rows)", await AskAsync(tables, new { operation = "sum" })); // "Total Cereal" adds nothing up
        Assert.StartsWith("1 row", await AskAsync(tables, new { operation = "count", where = "Note = empty" }));

        Assert.Equal(["Column 1", "Column 2"], (await OfAsync("4,5\n6,7\n8,9"))[0].Columns.Select(c => c.Title)); // no titles
        Assert.Equal(["Name", "Name (2)", "Column 3"], (await OfAsync("Name,Name,\nA,B,C\nD,E,F"))[0].Columns.Select(c => c.Title));
        Assert.Empty(await OfAsync("just one line"));
        Assert.Empty(await Table.OfAsync(new("0", "letter.txt", ["a | b\nc | d\ne | f"]), NoPause)); // no file with tables
        var years = await OfAsync("City,2024,2025\nRome,5,7\nOslo,1,2");
        Assert.StartsWith("Sum of 2025: 9", await AskAsync(years, new { operation = "sum", column = "2025" }));
        Assert.Contains("With numbers there are: 2024, 2025.", await AskAsync(years, new { operation = "sum" }, fails: true));

        var days = await OfAsync("When,Hours\n03/04/2026,2\n05/06/2026,3");
        Assert.Contains("not certain whether When has the day or the month first", await AskAsync(days, new { operation = "sum", column = "Hours", group_by = "month of When" }));
        days = await OfAsync("When,Hours\n03/04/2026,2\n25/06/2026,3");
        Assert.Equal("Sum of Hours for each month of When:\n2026-04: 2\n2026-06: 3", await AskAsync(days, new { operation = "sum", column = "Hours", group_by = "month of When" }));
    }

    /// <summary>Whoever adds these up, too, counts everything twice.</summary>
    [Fact]
    public async Task Rows_with_totals_are_left_out_and_only_those()
    {
        var parts = await SheetsAsync(("Costs", "Item | Cost\nPaint | 10\nWood | 20\nSubtotal | 30\nLamp | 5\nCable | 7\nSubtotal | 12\nTotal | 42"));
        Assert.Equal("Sum of Cost: 42 (from 4 rows)\n(3 rows with totals were left out.)", await AskAsync(parts, new { operation = "sum" }));
        Assert.StartsWith("The largest single Cost is 20.", await AskAsync(parts, new { operation = "largest" }));
        Assert.Equal("Sum of Cost: 60.5 (from 3 rows)\n(A row with the total was left out.)", await AskAsync(await SheetsAsync(("Costs", "Item | Shop | Date | Cost\nA | x | 2026-01-01 | 10\nB | y | 2026-01-02 | 20.5\nC | x | 2026-01-03 | 30\n |  |  | 60.5")), new { operation = "sum" })); // without a word
        Assert.Equal("Sum of Cost: 60 (from 4 rows)", await AskAsync(await OfAsync("Item,Shop,Cost\nA,x,10\nB,y,10\nC,x,10\nD,z,30"), new { operation = "sum" })); // by chance: a full row
        Assert.StartsWith("Sum of Cost: 130 (from 4 rows)", await AskAsync(await OfAsync("Item,Cost\nA,10\nB,20\nC,30\nTotal,70"), new { operation = "sum" })); // says so, but it is wrong or something else
    }

    [Fact]
    public async Task Several_tables_and_what_the_model_is_told_of_them()
    {
        var tables = await SheetsAsync(("Sales", Sales), ("Staff", "Name | City | Salary\nAnn | Rome | 3000\nBob | Oslo | 4000\nCid | Rome | 3500"));
        var tool = TableTool.For(tables)!;
        output.WriteLine(Tools.Definition(tool));
        using var schema = JsonDocument.Parse(tool.Schema);
        Assert.Equal("Sales Staff", string.Join(' ', schema.RootElement.GetProperty("properties").GetProperty("table").GetProperty("enum").EnumerateArray().Select(t => t.GetString())));
        Assert.Contains("Table \"Sales\" has 5 rows and the columns Date (dates), Customer (Miller, Rossi, Smith and Sons, Dupont), Country (Germany, Italy, France), Amount (numbers), Paid (yes, no).", tool.Hint);
        Assert.False(tool.Risky);
        Assert.StartsWith("Sum of Salary where City = Rome: 6500", await AskAsync(tables, new { operation = "sum", column = "Salary", where = "City = Rome" })); // only one has it
        Assert.StartsWith("3 rows", await AskAsync(tables, new { table = "staff", operation = "count" }));
        Assert.Equal("Say which table: Sales, Staff.", await AskAsync(tables, new { operation = "count" }, fails: true));
        Assert.Contains("There is no table", await AskAsync(tables, new { table = "Stock", operation = "count" }, fails: true));
        Assert.Null(TableTool.For([]));
        Assert.DoesNotContain(CodeTool.Name, tool.Hint);
        Assert.EndsWith($"call {CodeTool.Name}.", TableTool.For(tables, programs: true)!.Hint);
        Assert.DoesNotContain("\"table\"", TableTool.For([tables[1]])!.Schema);
        var wide = await OfAsync(string.Join(',', Enumerable.Range(1, 300).Select(i => $"A rather long title of a column {i}")) + "\n" + string.Join(',', Enumerable.Range(1, 300)) + "\n" + string.Join(',', Enumerable.Range(1, 300)));
        Assert.InRange(Gist.Tokens(Tools.Definition(TableTool.For(wide)!)), 100, 900);
        var cut = await Table.OfAsync(new("0", "a.csv", ["a,b\n1,2\n3,4"], Cut: true), NoPause);
        Assert.Contains("rows at its end are missing here", await AskAsync(cut, new { operation = "sum", column = "b" }));
    }

    /// <summary>About the most that is kept of a file, against the same worked out another way.</summary>
    [Fact]
    public async Task A_large_table_is_worked_out_exactly_and_quickly()
    {
        var random = new Random(864);
        var countries = new[] { "Germany", "Italy", "France", "Norway" };
        var rows = Enumerable.Range(0, 60_000).Select(i => (Day: new DateOnly(2024, 1, 1).AddDays(random.Next(900)), Country: countries[random.Next(4)], Cents: random.Next(-5000, 2_000_000))).ToList();
        var text = new StringBuilder("Day;Country;Amount\n");
        foreach (var (day, country, cents) in rows) text.Append(day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(';').Append(country).Append(';').Append((cents / 100m).ToString("#,##0.00", CultureInfo.GetCultureInfo("de-DE"))).Append(" €\n");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var pauses = 0;
        var tables = await Table.OfAsync(new("0", "large.csv", [text.ToString()]), () => { pauses++; return ValueTask.CompletedTask; });
        output.WriteLine($"{text.Length:N0} characters read in {clock.ElapsedMilliseconds} ms, {pauses} pauses");
        Assert.Equal((60_000, true), (tables[0].Count, pauses > 60_000));
        clock.Restart();
        string Money(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture) + " €";
        Assert.StartsWith($"Sum of Amount: {Money(rows.Sum(r => (long)r.Cents))} (from 60000 rows)", await AskAsync(tables, new { operation = "sum", column = "Amount" }));
        Assert.StartsWith($"Sum of Amount where Country = Norway and Day = 2025: {Money(rows.Where(r => r.Country == "Norway" && r.Day.Year == 2025).Sum(r => (long)r.Cents))}", await AskAsync(tables, new { operation = "sum", column = "Amount", where = "Country = Norway and Day = 2025" }));
        var months = await AskAsync(tables, new { operation = "sum", column = "Amount", group_by = "month of Day" });
        foreach (var month in rows.GroupBy(r => r.Day.ToString("yyyy-MM", CultureInfo.InvariantCulture))) Assert.Contains($"\n{month.Key}: {Money(month.Sum(r => (long)r.Cents))}", months);
        output.WriteLine($"three answers in {clock.ElapsedMilliseconds} ms");
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TableTool.UseAsync(tables, null, """{"operation":"count"}""", NoPause, stop.Token));
    }
}
