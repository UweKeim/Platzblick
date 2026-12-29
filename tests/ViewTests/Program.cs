using Platzblick.Core;

const string RootPath = @"C:\Prüfdaten mit Leerzeichen";

(string Caption, Action Verify)[] tests =
[
    ("Leere Ansicht und Anteil bei 0 Byte", VerifyEmpty),
    ("Baumstruktur, lange Größen, ausgeklappte und wieder geschlossene Ordner", VerifyTree),
    ("Sortierrichtungen und unabhängige Sortierung je Ordnerebene", VerifySorting),
    ("Übersprungene Einträge und Gleichstände im Baum und in der Suche", VerifySkipped),
    ("Globale Suche nach Namen, Ordnern und Anteilen", VerifySearch),
    ("Datei- und Ordnertreffer vor der Ergebnisbegrenzung filtern", VerifySearchKind),
    ("Größte Dateien je Zweig, Mindestgröße, Dateiendung und Name", VerifyFileFilter),
    ("Viele Geschwister, alle Treffer und die besten 1000 in jeder Sortierung", VerifyWide),
    ("Seitenwechsel, Grenzwerte und Summen", VerifyPages),
    ("Tiefer Baum und Windows-Pfade oberhalb von MAX_PATH", VerifyDeep),
    ("Abbruch vor dem Start und während paralleler Abfragen", VerifyCancellation)
];

foreach (var (caption, verify) in tests)
{
    verify();
    Console.WriteLine($"OK · {caption}");
}

static View Read(Folder root, Order order = Order.Name, bool descending = false,
    string search = "", HashSet<string>? expanded = null, CancellationToken token = default,
    FileFilter? filter = null, SearchKind kind = SearchKind.All) =>
    Views.Build(root, expanded ?? [], search, order, descending, token, filter: filter, kind: kind);

static Folder MakeFolder(string name, Folder[] folders, DiskFile[] files, int skipped = 0) =>
    new(name, folders, files, folders.Sum(folder => folder.Bytes) + files.Sum(file => file.Bytes),
        folders.Sum(folder => folder.FileCount) + files.LongLength, skipped);

static void VerifyEmpty()
{
    var empty = MakeFolder(RootPath, [], []);
    var view = Read(empty);
    Check(view.Rows.Length == 0 && view.Matches == 0, "Für den leeren Stamm erscheinen keine Zeilen.");
    view = Read(empty, search: "Prüfdaten");
    Check(view.Rows.Length == 0 && view.Matches == 0, "Der Stammordner zählt auch bei der Suche nicht als Treffer.");

    var root = MakeFolder(RootPath, [MakeFolder("leer", [], [], 2)], [new("null.bin", 0)]);
    view = Read(root, order: Order.Share, expanded: [Path.Join(RootPath, "leer")]);
    Check(view.Rows.All(row => row.Fraction == 0), "Alle Anteile bei 0 Byte sind 0.");
    Check(view.Rows[0] is { IsFolder: true, Expanded: false, HasChildren: false, Skipped: 2 },
        "Ein leerer Ordner kann übersprungene Einträge melden, bleibt aber ohne Aufklappaktion.");
    Check(view.Rows[1] is { IsFolder: false, FileCount: 1, Bytes: 0 }, "Eine leere Datei zählt als Datei.");
}

static void VerifyTree()
{
    const long large = 5L * 1024 * 1024 * 1024;
    var deep = MakeFolder("Wörter", [], [new("Änderung.txt", large)], 1);
    var folder = MakeFolder("Übersicht", [deep], [new("null.txt", 0)], 3);
    var root = MakeFolder(RootPath, [folder], [new("außen.txt", large / 2)]);
    var parentPath = Path.Join(RootPath, folder.Name);
    var deepPath = Path.Join(parentPath, deep.Name);

    var view = Read(root, expanded: [parentPath.ToLowerInvariant(), deepPath.ToLowerInvariant()]);
    Check(view.Matches == 5 && view.Rows.Length == 5, "Alle fünf sichtbaren Zeilen werden gezählt.");
    Names(view, "außen.txt", "Übersicht", "null.txt", "Wörter", "Änderung.txt");
    Check(view.Rows[1] is { Depth: 0, IsFolder: true, FileCount: 2, Skipped: 3, Expanded: true, HasChildren: true },
        "Der Ordner trägt seine Summen und seinen Aufklappzustand.");
    Check(view.Rows[4] is { Depth: 2, IsFolder: false, Bytes: large, Fraction: 1 },
        "Eine große, verschachtelte Datei hat den erwarteten Anteil.");
    Check(view.Rows[4].FullPath == Path.Join(deepPath, "Änderung.txt"), "Pfade behalten die Schreibweise des Modells.");
    Check(Math.Abs(view.Rows[1].Fraction - 2d / 3) < 1e-12, "Ein Ordneranteil bezieht sich auf seine Elternebene.");

    view = Read(root, expanded: [deepPath]);
    Names(view, "außen.txt", "Übersicht");
    Check(view.Rows[1] is { Expanded: false, HasChildren: true }, "Zuklappen verbirgt auch offene Nachfahren.");
    Names(Read(root, expanded: [parentPath, deepPath]), "außen.txt", "Übersicht", "null.txt", "Wörter", "Änderung.txt");
    Names(Read(root, expanded: [Path.Join(RootPath, "ehemalig")]), "außen.txt", "Übersicht");
}

static void VerifySorting()
{
    var beta = MakeFolder("Beta", [], [new("Zwei", 10), new("Eins", 30)]);
    var alpha = MakeFolder("Alpha", [], [new("A", 10), new("B", 15), new("C", 25)]);
    var empty = MakeFolder("leer", [], []);
    var root = MakeFolder(RootPath, [beta, empty, alpha], [new("Echo", 0), new("Delta", 100)]);

    Names(Read(root, Order.Name), "Alpha", "Beta", "Delta", "Echo", "leer");
    Names(Read(root, Order.Name, true), "leer", "Echo", "Delta", "Beta", "Alpha");
    Names(Read(root, Order.Size), "Echo", "leer", "Beta", "Alpha", "Delta");
    Names(Read(root, Order.Size, true), "Delta", "Alpha", "Beta", "Echo", "leer");
    Names(Read(root, Order.Files), "leer", "Delta", "Echo", "Beta", "Alpha");
    Names(Read(root, Order.Files, true), "Alpha", "Beta", "Delta", "Echo", "leer");
    Names(Read(root, Order.Share), "Echo", "leer", "Beta", "Alpha", "Delta");
    Names(Read(root, Order.Share, true), "Delta", "Alpha", "Beta", "Echo", "leer");
    Names(Read(root, Order.Size, true, expanded: [Path.Join(RootPath, "Alpha"), Path.Join(RootPath, "Beta")]),
        "Delta", "Alpha", "C", "B", "A", "Beta", "Eins", "Zwei", "Echo", "leer");
}

static void VerifySkipped()
{
    var first = MakeFolder("Fund-A", [MakeFolder("Fund-y", [], [], 1)], [new("Fund-Selbst", 10)], 3);
    var second = MakeFolder("Fund-B", [MakeFolder("Fund-y", [], [], 1)], [], 3);
    var none = MakeFolder("Fund-c", [], []);
    var most = MakeFolder("Fund-Gross", [], [], int.MaxValue);
    var root = MakeFolder(RootPath, [second, none, first, most, MakeFolder("Fund-C", [], [])], [new("Fund-Datei", 100)]);
    var expanded = new HashSet<string> { Path.Join(RootPath, first.Name) };

    var tree = Read(root, Order.Skipped, expanded: expanded);
    Names(tree, "Fund-C", "Fund-c", "Fund-Datei", "Fund-A", "Fund-Selbst", "Fund-y", "Fund-B", "Fund-Gross");
    Check(tree.Rows.Select(row => row.Skipped).SequenceEqual(new[] { 0, 0, 0, 3, 0, 1, 3, int.MaxValue }),
        "Dateien melden 0 und die Ordner behalten ihre vorhandenen Summen.");
    Names(Read(root, Order.Skipped, true, expanded: expanded),
        "Fund-Gross", "Fund-A", "Fund-y", "Fund-Selbst", "Fund-B", "Fund-C", "Fund-c", "Fund-Datei");

    var ascending = Read(root, Order.Skipped, search: "fund-");
    Names(ascending, "Fund-C", "Fund-c", "Fund-Datei", "Fund-Selbst", "Fund-y", "Fund-y", "Fund-A", "Fund-B", "Fund-Gross");
    var descending = Read(root, Order.Skipped, true, "fund-");
    Names(descending, "Fund-Gross", "Fund-A", "Fund-B", "Fund-y", "Fund-y", "Fund-C", "Fund-c", "Fund-Datei", "Fund-Selbst");

    var expectedPaths = new[] { Path.Join(RootPath, second.Name, "Fund-y"), Path.Join(RootPath, first.Name, "Fund-y") };
    foreach (var view in new[] { ascending, descending })
    {
        Check(view.Matches == 9 && view.Rows.Where(row => row.Name == "Fund-y").Select(row => row.FullPath).SequenceEqual(expectedPaths),
            "Gleichnamige Treffer bleiben in der Reihenfolge, in der die Suche sie gefunden hat.");
    }

    var empty = MakeFolder(RootPath, [], [], 1);
    foreach (var reverse in new[] { false, true })
    {
        Names(Read(empty, Order.Skipped, reverse));
        var noMatches = Read(root, Order.Skipped, reverse, "fehlt");
        Check(noMatches.Rows.Length == 0 && noMatches.Matches == 0, "Ohne Treffer bleibt die Suche leer.");
    }
}

static void VerifySearch()
{
    var first = MakeFolder("Fund A", [], [new("Änderung.bin", 39), new("intern", 1)], 3);
    var second = MakeFolder("Fund B", [], [new("Änderung.bin", 200), new("extern", 800)]);
    var root = MakeFolder(RootPath, [first, second], []);
    var opened = new HashSet<string> { Path.Join(RootPath, "Fund B") };

    var view = Read(root, Order.Share, true, "äNDERUNG", opened);
    Check(view.Matches == 2 && view.Rows is [{ Bytes: 39 }, { Bytes: 200 }],
        "Die globale Anteilsreihenfolge bezieht sich auf den jeweiligen Elternordner.");
    Check(view.Rows[0].FullPath == Path.Join(RootPath, "Fund A", "Änderung.bin"),
        "Ein Treffer unter einem geschlossenen Ordner erhält seinen absoluten Pfad.");
    Check(view.Rows[0].Fraction == 39d / 40 && view.Rows[1].Fraction == 200d / 1000,
        "Treffer besitzen die erwarteten Anteile.");
    Check(Read(root, Order.Size, true, "änderung").Rows is [{ Bytes: 200 }, { Bytes: 39 }],
        "Sortieren nach Größe erzeugt die umgekehrte Reihenfolge.");
    Check(view.Rows.All(row => row.Depth == 0 && !row.Expanded && !row.HasChildren), "Die Suche ist eine flache Liste.");

    view = Read(root, search: "unD ", expanded: opened);
    Names(view, "Fund A", "Fund B");
    Check(view.Rows[0] is { IsFolder: true, Depth: 0, Expanded: false, HasChildren: false, Skipped: 3, FileCount: 2 },
        "Ordner erscheinen in der Suche mit Summen und ohne Aufklappaktion.");
    Check(Read(root, search: "fund a\\änderung").Matches == 0, "Die Suche prüft ausschließlich Namen.");
    Check(Read(root, search: "Prüfdaten").Matches == 0, "Der absolute Stammpfad ist kein Treffer.");
    Check(Read(root, search: "nicht vorhanden").Matches == 0, "Eine erfolglose Suche liefert 0 Treffer.");
    var sameNames = Read(root, search: "änderung");
    Check(sameNames.Rows.Select(row => row.FullPath).SequenceEqual(
        Read(root, search: "änderung", expanded: opened).Rows.Select(row => row.FullPath)),
        "Die Reihenfolge gleichnamiger Suchtreffer bleibt bei jeder Abfrage gleich.");
}

static void VerifySearchKind()
{
    var child = MakeFolder("Unterordner", [MakeFolder("Äpfel", [], [new("leer", 0)], 2)], [new("Äpfel.txt", 1)]);
    var root = MakeFolder(RootPath, [child], [new("Äpfel", 0)]);
    var folders = Read(root, search: "äPFEL", kind: SearchKind.Folders);
    Check(folders.Matches == 1 && folders.Rows is [{ Name: "Äpfel", IsFolder: true, FileCount: 1, Skipped: 2 }],
        "Ordner unter einem anders benannten Elternordner behalten ihre Summen.");
    var files = Read(root, search: "äpfel", kind: SearchKind.Files);
    Check(files.Matches == 2 && files.Rows.All(row => !row.IsFolder), "Nur Dateien, einschließlich Nullbyte-Dateien.");
    Check(Read(root, search: "äpfel").Matches == 3, "Die normale Suche findet beide Arten.");
    Check(Read(root, search: ".txt", kind: SearchKind.Folders).Matches == 0, "Kein passender Ordner.");
    Check(Read(root, kind: SearchKind.Files).Rows.SequenceEqual(Read(root).Rows), "Leere Suche verändert den Baum nicht.");
    Check(Read(root, search: "äpfel", filter: new(RootPath), kind: SearchKind.Folders).Rows.SequenceEqual(files.Rows),
        "Die reine Dateiliste ignoriert die Ordnerwahl der Namenssuche.");

    var branches = Enumerable.Range(1, 1205).Select(i =>
        MakeFolder($"Test {i:D4}", [], [new($"Test {i:D4}.bin", i)])).ToArray();
    var many = MakeFolder(RootPath, branches, []);
    foreach (var kind in Enum.GetValues<SearchKind>())
    foreach (bool descending in new[] { false, true })
    {
        var result = Read(many, Order.Size, descending, "test", kind: kind);
        var sizes = Enumerable.Range(1, 1205).Select(i => (long)(descending ? 1206 - i : i));
        if (kind == SearchKind.All) sizes = sizes.SelectMany(value => new[] { value, value });
        Check(result.Matches == (kind == SearchKind.All ? 2410 : 1205) &&
            result.Rows.Select(r => r.Bytes).SequenceEqual(sizes.Take(1000)) &&
            result.Rows.All(row => kind == SearchKind.All || row.IsFolder == (kind == SearchKind.Folders)),
            "Art vor Trefferzählung, Sortierung und Begrenzung anwenden.");
    }
    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    ExpectCanceled(() => Read(many, search: "test", token: canceled.Token, kind: SearchKind.Folders), canceled.Token);
}

static void VerifyFileFilter()
{
    const long large = 6L * 1024 * 1024 * 1024;
    var nested = MakeFolder("Bild.jpg", [], [new("Bild.JPG", large), new("Bild2.jpg", large - 1)]);
    var branch = MakeFolder("Fotos", [nested], [new("Bild.JPG", large), new("ohne", 0), new("Paket.tar.gz", 9),
        new("Bildjpg", 11), new("Bild.jpg.bak", 8), new("Test.jpg", 12)]);
    var neighbor = MakeFolder("Fotos-alt", [], [new("Bild.JPG", large + 1)]);
    var root = MakeFolder(RootPath, [neighbor, branch, MakeFolder("leer", [], [], 1)], [new("Bild.JPG", large + 2)]);
    var scope = Path.Join(RootPath, branch.Name);
    var filter = new FileFilter(scope);
    var list = Read(root, Order.Size, true, filter: filter);
    Names(list, "Bild.JPG", "Bild.JPG", "Bild2.jpg", "Test.jpg", "Bildjpg", "Paket.tar.gz", "Bild.jpg.bak", "ohne");
    Check(list.Matches == 8 && list.Rows.All(r => !r.IsFolder && r.Depth == 0 && !r.HasChildren && r.Page == null),
        "Der geschlossene Zweig liefert nur Dateien, einschließlich Nullbytes und Unterordnern.");
    Check(list.Rows[0].FullPath == Path.Join(scope, "Bild.JPG") &&
        list.Rows[1].FullPath == Path.Join(scope, nested.Name, "Bild.JPG"), "Gleichstände behalten ihren Fundort.");
    Names(Read(root, Order.Size, search: "bIlD", filter: new(scope, " jpg ")), "Bild2.jpg", "Bild.JPG", "Bild.JPG");
    Names(Read(root, search: "BILD", filter: new(scope, ".Jpg", large)), "Bild.JPG", "Bild.JPG");
    Names(Read(root, filter: new(scope, "tar.gz")), "Paket.tar.gz");
    Names(Read(root, filter: new(RootPath, MinimumBytes: large + 1)), "Bild.JPG", "Bild.JPG");
    Names(Read(root, filter: new(scope, MinimumBytes: long.MaxValue)));
    Names(Read(root, filter: new(scope, MinimumBytes: -1)));
    Names(Read(root, filter: new(Path.Join(RootPath, "leer"))));
    Names(Read(root, filter: new(Path.Join(RootPath + "-alt", "Fotos"))));
    Names(Read(root, filter: new(Path.Join(RootPath, "..", "Fotos"))));
    Names(Read(MakeFolder(RootPath, [neighbor, branch with { Name = "FOTOS" }], []), filter: filter));
    Check(Read(root, search: "Bild").Rows.Any(r => r.IsFolder), "Normale Suche findet weiter Ordner.");
    foreach (var path in new[] { @"C:\", @"\\Server\Freigabe" })
    {
        var drive = MakeFolder(path, [branch], []);
        var result = Read(drive, filter: new(Path.Join(path, branch.Name), "gz"));
        Check(result.Rows.Single().FullPath == Path.Join(path, branch.Name, "Paket.tar.gz"),
            "Laufwerks- und Freigabewurzeln behalten ihre Pfadtrenner.");
    }
}

static void VerifyWide()
{
    const int width = 30000;
    var files = new DiskFile[width];
    var folders = new Folder[1200];
    for (var index = 0; index < width; index++)
    {
        var id = index * 7919 % width;
        files[index] = new($"Treffer-{id:D5}.bin", id % 1200);
    }
    for (var index = 0; index < folders.Length; index++)
        folders[index] = MakeFolder($"Treffer-Ordner-{index:D4}", [], [new("Schatten", index), new("null", 0)], index % 9);
    var root = MakeFolder(RootPath, folders, files);
    var all = files.Select(f => new Row(f.Name, "", false, f.Bytes, 1, 0, 0, (double)f.Bytes / root.Bytes, false, false))
        .Concat(folders.Select(f => new Row(f.Name, "", true, f.Bytes, f.FileCount, f.Skipped, 0, (double)f.Bytes / root.Bytes, false, false)))
        .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    foreach (var order in Enum.GetValues<Order>())
    {
        foreach (var descending in new[] { false, true })
        {
            var search = Read(root, order, descending, "treffer-");
            var reference = order switch
            {
                Order.Size => ByValue(all, row => row.Bytes, descending),
                Order.Share => ByValue(all, row => row.Fraction, descending),
                Order.Files => ByValue(all, row => row.FileCount, descending),
                Order.Skipped => ByValue(all, row => row.Skipped, descending),
                _ => descending ? all.Reverse() : all
            };
            var page = Read(root, order, descending);
            Check(page.Rows.Length == 101 && page.Rows.Skip(1).Select(r => r.Name).SequenceEqual(reference.Take(100).Select(r => r.Name)),
                "Die erste Seite stimmt mit der Referenz überein.");
            Check(search.Matches == all.Length && search.Rows.Length == 1000,
                "Trefferzahl und Listenlimit sind unabhängig voneinander.");
            Check(search.Rows.Select(row => row.Name).SequenceEqual(reference.Take(1000).Select(row => row.Name)),
                $"Die besten Treffer stimmen mit der Referenz überein ({order}, absteigend {descending}).");
            if (order == Order.Skipped)
            {
                foreach (var offset in new[] { all.Length / 2, all.Length - PageInfo.Limit })
                {
                    var requested = new Dictionary<string, int> { [root.Name] = offset };
                    var result = Views.Build(root, [], "", order, descending, default, requested);
                    Check(result.Rows[0].Page?.Offset == offset &&
                        result.Rows.Skip(1).Select(row => row.Name).SequenceEqual(reference.Skip(offset).Take(PageInfo.Limit).Select(row => row.Name)),
                        $"Die Seite ab {offset} stimmt mit der Referenz überein ({order}, absteigend {descending}).");
                }
            }
        }
    }

    var largest = Read(root, Order.Size, true, filter: new(RootPath, ".bin", 500));
    var expected = files.Where(f => f.Bytes >= 500).OrderByDescending(f => f.Bytes).ThenBy(f => f.Name).ToArray();
    Check(largest.Matches == expected.Length &&
        largest.Rows.Select(r => r.Name).SequenceEqual(expected.Take(1000).Select(f => f.Name)),
        "Das Limit gilt erst nach dem Filtern und alle passenden Dateien zählen.");

    var descendants = Read(root, search: "SCHATTEN");
    Check(descendants.Matches == folders.Length && descendants.Rows.Length == 1000,
        "Auch gleichnamige Dateien in vielen verschiedenen Ordnern werden separat gezählt.");
}

static IEnumerable<Row> ByValue<T>(IEnumerable<Row> rows, Func<Row, T> selector, bool descending) =>
    descending ? rows.OrderByDescending(selector) : rows.OrderBy(selector);

static void VerifyPages()
{
    foreach (var count in new[] { 99, 100, 101, 200, 201, 5017 })
    {
        var folder = MakeFolder("Ebene", [], Enumerable.Range(1, count).Select(i => new DiskFile($"{i:D4}", i)).ToArray());
        var root = MakeFolder(RootPath, [folder], [new("Ende", 0)]);
        var path = Path.Join(RootPath, "Ebene");
        var paths = new HashSet<string> { path };
        var seen = new List<long>();
        for (int i = 0; i < count; i += PageInfo.Limit)
        {
            var result = Views.Build(root, paths, "", Order.Size, true, default, new Dictionary<string, int> { [path] = i });
            Check(result.Rows[0].Expanded && result.Rows[^1].Name == "Ende", "Geschwister bleiben sichtbar.");
            var page = result.Rows[1].Page;
            Check((count > 100) == (page != null), "Seitengrenze falsch.");
            var entries = result.Rows.Where(r => r.Depth == 1 && r.Page == null).Select(r => r.Bytes).ToArray();
            if (page != null)
            {
                Check(page.OtherBytes + entries.Sum() == folder.Bytes && page.Total == count && page.FilesOnly, "Summen falsch.");
                Check(page.Offset == i && page.HasPrevious == (i != 0) && page.HasNext == (i + 100 < count), "Navigation falsch.");
                Check(result.Rows[1].FullPath == "", "Navigation darf kein Löschziel sein.");
            }
            seen.AddRange(entries);
        }
        Check(seen.SequenceEqual(Enumerable.Range(1, count).Reverse().Select(i => (long)i)), "Seiten unvollständig.");
        var last = Views.Build(root, paths, "", Order.Size, true, default, new Dictionary<string, int> { [path] = 9000 });
        Check(last.Rows[^2].Bytes == 1, "Letzte Seite nach Löschen.");
        Check(Read(root, search: "0001").Rows is [{ Bytes: 1 }], "Suche auf letzter Seite.");
    }
}

static void VerifyDeep()
{
    const int depth = 1200;
    var leaf = MakeFolder("Ebene", [], [new("Katze.dat", 27)]);
    for (var index = 1; index < depth; index++)
        leaf = MakeFolder("Ebene", [leaf], []);
    var root = MakeFolder(RootPath, [leaf], []);

    var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var path = RootPath;
    for (var index = 0; index < depth; index++)
    {
        path = Path.Join(path, "Ebene");
        expanded.Add(path);
    }
    var expected = Path.Join(path, "Katze.dat");
    Check(expected.Length > 260, "Testpfad überschreitet MAX_PATH.");
    var tree = Read(root, expanded: expanded);
    Check(tree.Rows.Length == depth + 1 && tree.Rows[^1].Depth == depth && tree.Rows[^1].FullPath == expected,
        "Tiefste sichtbare Datei bleibt erreichbar.");
    var search = Read(root, search: "Katze");
    Check(search.Rows is [{ Depth: 0, Bytes: 27, Fraction: 1 }] && search.Rows[0].FullPath == expected,
        "Globale Suche findet die Datei auch im geschlossenen tiefen Baum.");
    foreach (var scope in new[] { RootPath, path })
        Check(Read(root, filter: new(scope)).Rows.Single().FullPath == expected,
            "Auch bei tiefem Startordner bleibt der vollständige Pfad erhalten.");
}

static void VerifyCancellation()
{
    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    var empty = MakeFolder(RootPath, [], []);
    ExpectCanceled(() => Read(empty, token: canceled.Token), canceled.Token);
    ExpectCanceled(() => Read(empty, search: "finde", token: canceled.Token), canceled.Token);

    var files = new DiskFile[1_000_000];
    Array.Fill(files, new DiskFile("finde", 1));
    var busy = MakeFolder(RootPath, [], files);
    foreach (var (search, filter) in new (string, FileFilter?)[] { ("", null), ("finde", null), ("", new(RootPath)) })
    {
        using var source = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        var work = Task.Factory.StartNew(() =>
        {
            started.Set();
            return Read(busy, Order.Skipped, search: search, token: source.Token, filter: filter);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Check(started.Wait(TimeSpan.FromSeconds(5)), "Hintergrundabfrage startet.");
        var other = Read(MakeFolder(RootPath, [], [new("andere Datei", 7)]));
        Names(other, "andere Datei");
        // Direkt vom Testthread abbrechen. Ein Timer kann erst nach der Abfrage eingeplant werden.
        source.Cancel();
        ExpectCanceled(() => work.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), source.Token);
    }
}

static void ExpectCanceled(Action action, CancellationToken token)
{
    try
    {
        action();
    }
    catch (OperationCanceledException exception) when (exception.CancellationToken == token)
    {
        return;
    }
    throw new InvalidOperationException("Erwarteter Abbruch der Abfrage fehlt.");
}

static void Names(View view, params string[] expected)
{
    Check(view.Rows.Select(row => row.Name).SequenceEqual(expected),
        $"Erwartete Reihenfolge {string.Join(", ", expected)}.");
}

static void Check(bool success, string message)
{
    if (!success)
        throw new InvalidOperationException(message);
}
