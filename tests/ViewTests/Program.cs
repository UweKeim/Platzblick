using Platzblick.Core;

const string RootPath = @"C:\Prüfdaten mit Leerzeichen";

(string Caption, Action Verify)[] tests =
[
    ("Leere Ansicht und Anteil bei 0 Byte", VerifyEmpty),
    ("Baumstruktur, lange Größen, ausgeklappte und wieder geschlossene Ordner", VerifyTree),
    ("Sortierrichtungen und unabhängige Sortierung je Ordnerebene", VerifySorting),
    ("Übersprungene Einträge und Gleichstände im Baum und in der Suche", VerifySkipped),
    ("Gleichnamige Treffer und Suchspeicher in 50.000 Unterordnern", VerifyLeafSearch),
    ("Globale Suche nach Namen, Ordnern und Anteilen", VerifySearch),
    ("Datei- und Ordnertreffer vor der Ergebnisbegrenzung filtern", VerifySearchKind),
    ("Größte Dateien je Zweig, Mindestgröße, Dateiendung und Name", VerifyFileFilter),
    ("Platzverteilung mit Größen, Ebenen, Rest und Gleichständen", VerifySpaceMap),
    ("Proportionale Platzverteilung mit schmalen und extremen Flächen", VerifySpaceMapGeometry),
    ("Platzverteilung mit einer Million Geschwistern und begrenztem Speicher", VerifyLargeSpaceMap),
    ("Dateitypen im Zweig, Unicode und exakte Einzeldateien", VerifyFileTypes),
    ("Dateitypen mit Seiten, Sortierrichtungen und Gleichständen", VerifyTypePages),
    ("Dateitypen mit Speichergrenzen, Restsumme und einer Million Dateien", VerifyTypeLimits),
    ("Vergleich nach Namen, Zuwachs, Bereinigung und Neustart", VerifyComparison),
    ("Vergleich mit Unterbrechungen, fehlenden Rechten und unvollständigen Summen", VerifyComparisonIssues),
    ("Vergleich mit Seiten, sehr breiten Ebenen und Abbruch", VerifyComparisonPages),
    ("Gespeicherte Scans, Vergleich, fehlerhafte Stände und sicherer Wiederanlauf", ScanHistoryTests.Run),
    ("Unveränderte Seiten, parallele Sortierung und Freigabe alter Ordner", VerifyPageReuse),
    ("Viele Geschwister, alle Treffer und die besten 1000 in jeder Sortierung", VerifyWide),
    ("Seitenwechsel, Grenzwerte und Summen", VerifyPages),
    ("Gezielter Ordnersprung über mehrere Seiten und Ebenen", VerifyLocateFolder),
    ("Dateisprung mit unabhängigen Seiten im Baum und innerhalb einer Gruppe", VerifyLocateFile),
    ("Direkte kleine Dateien, Schwellenwert, Pfade und Anteile", VerifyGroups),
    ("Unabhängige Gruppenseiten, Sortieren und Schrumpfen", VerifyGroupPages),
    ("Ordnersprung bei gleichnamiger Gruppe an der Seitengrenze", VerifyGroupLocation),
    ("Erste und letzte Seite einer Million gruppierter Dateien", VerifyLargeGroup),
    ("Tiefer Baum und Windows-Pfade oberhalb von MAX_PATH", VerifyDeep),
    ("Merkliste und Referenzsumme für Dateien, Ordner und aktuelle Snapshots", VerifyBookmarks),
    ("Merkliste mit 199, 200 und 201 Zielen", VerifyBookmarkLimits),
    ("Merkliste mit 1.200 Ordnerebenen", VerifyDeepBookmarks),
    ("200 Merkziele unter einer Million Dateien", VerifyLargeBookmarks),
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

static void VerifyLeafSearch()
{
    var branches = Enumerable.Range(0, 50_000).Select(i =>
        MakeFolder($"Fotos {i:D5}", [], [new("Bild.png", i)])).ToArray();
    var scope = Path.Join(RootPath, "Archiv");
    var root = MakeFolder(RootPath, [MakeFolder("Leer", [], []),
        MakeFolder("Archiv", branches, [new("Bild.png", 50_000)])], [new("Bild.png", 50_001)]);

    var before = GC.GetAllocatedBytesForCurrentThread();
    var none = Read(root, search: "fehlt");
    var all = Read(root, Order.Size, true, "Bild.png");
    var scoped = Read(root, Order.Size, false, filter: new(scope, ".png"));
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Check(allocated < 1_500_000, $"Suchspeicher für drei Abfragen: {allocated}");
    Check(none.Matches == 0 && all.Matches == 50_002 && scoped.Matches == 50_001 &&
        all.Rows.Length == 1000 && scoped.Rows.Length == 1000, "Suchumfang und Begrenzung");
    Check(all.Rows[0].FullPath == Path.Join(RootPath, "Bild.png") &&
        all.Rows[1].FullPath == Path.Join(scope, "Bild.png"), "Dateien höherer Ebenen");
    string Expected(int index) => Path.Join(scope, branches[index].Name, "Bild.png");
    for (int i = 0; i < scoped.Rows.Length; i++)
    {
        Check(scoped.Rows[i].FullPath == Expected(i), "Aufsteigende Treffer im Teilbaum");
        if (i >= 2) Check(all.Rows[i].FullPath == Expected(50_001 - i), "Absteigende Treffer im ganzen Baum");
    }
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

static void VerifySpaceMap()
{
    var zero = MakeFolder("leer", [], [new("leer.bin", 0)], 2);
    var nested = MakeFolder("Innen", [], [new("unten.bin", 17)], 1);
    var branch = MakeFolder("Daten", [nested, zero], [new("direkt.bin", 91), new("leer.bin", 0)], 3);
    var root = MakeFolder(RootPath, [branch, zero], [new("außen.bin", 47)], 6);
    var scope = Path.Join(RootPath, branch.Name);
    var empty = SpaceMap.Build(MakeFolder(RootPath, [], []), RootPath, default);
    Check(empty is { Bytes: 0, Items.Length: 0, Skipped: 0, Missing: false } && empty.Layout(50, 50).Length == 0,
        "Der leere Stamm liefert eine leere Karte.");
    Check(SpaceMap.Build(root, Path.Join(scope, zero.Name), default) is
        { Bytes: 0, Items.Length: 0, Skipped: 2, Missing: false }, "Nullbyte-Einträge belegen keinen Platz.");
    Check(SpaceMap.Build(root, scope, default) is { Bytes: 108, Skipped: 3, Missing: false, Items:
        [{ Name: "direkt.bin", Bytes: 91, IsFolder: false, Count: 1 }, { Name: "Innen", Bytes: 17, IsFolder: true, Count: 1 }] },
        "Nur unmittelbare Kinder erscheinen mit ihrer Größe. Auslassungen werden übernommen.");
    var single = SpaceMap.Build(root, Path.Join(scope, nested.Name), default);
    Check(single is { Bytes: 17, Skipped: 1, Items: [{ Name: "unten.bin", IsOther: false }] } &&
        single.Layout(800, 230) is [{ X: 0, Y: 0, Width: 800, Height: 230 }], "Eine Datei belegt die ganze Fläche.");
    Check(SpaceMap.Build(root, RootPath, default) is { Bytes: 155, Skipped: 6, Items:
        [{ Name: "Daten", Bytes: 108, IsFolder: true }, { Name: "außen.bin", Bytes: 47, IsFolder: false }] },
        "Der Stamm zählt direkte Ordner und Dateien ohne doppelte Untereinträge.");

    var changed = MakeFolder(RootPath, [branch with { Name = "Daten neu" }], [new("außen.bin", 21)]);
    Parallel.Invoke(() => Check(SpaceMap.Build(root, scope, default).Bytes == 108, "Der alte Snapshot bleibt lesbar."),
        () => Check(SpaceMap.Build(changed, scope, default).Missing, "Eine Umbenennung meldet den alten Pfad als fehlend."));
    foreach (var missing in new[] { "", RootPath + "-alt", scope.ToLowerInvariant(), Path.Join(scope, "fehlt"),
        Path.Join(scope, "direkt.bin"), Path.Join(scope, "..") })
        Check(SpaceMap.Build(root, missing, default) is { Bytes: 0, Items.Length: 0, Skipped: 0, Missing: true },
            "Nur exakte vorhandene Ordner lassen sich als Ausgangspunkt wählen.");

    for (int count = 12; count <= 13; count++)
    {
        var files = Enumerable.Range(1, count).Select(i => new DiskFile($"Datei-{i:D2}", 7)).Reverse().ToArray();
        var report = VerifyMapReference(MakeFolder(RootPath, [], [new("leer", 0), .. files]));
        Check(report.Items.Length == count && report.Items[^1].IsOther == (count == 13),
            "Erst beim dreizehnten positiven Eintrag erscheint eine Restfläche.");
    }

    var random = new Random(813);
    var folders = Enumerable.Range(0, 120).Select(i => MakeFolder($"Test-{i:D3}", [], [new("innen", random.Next(8))])).ToArray();
    var siblings = Enumerable.Range(0, 200).Select(i => new DiskFile($"test-{i:D3}", random.Next(8))).ToArray();
    var first = VerifyMapReference(MakeFolder(RootPath, folders, siblings));
    var second = VerifyMapReference(MakeFolder(RootPath, folders.Reverse().ToArray(), siblings.Reverse().ToArray()));
    Check(first.Items.SequenceEqual(second.Items), "Auch an der Auswahlgrenze entscheidet der Name reproduzierbar.");
    Check(first.Items[^1].Bytes > first.Items[0].Bytes, "Der Rest bleibt in der Liste am Ende, auch wenn er die größte Fläche bildet.");
    VerifyMapAreas(first, 850, 330);

    var json = System.Text.Json.JsonSerializer.Serialize(first);
    var decoded = System.Text.Json.JsonSerializer.Deserialize<SpaceMap>(json)!;
    Check(!json.Contains(nameof(MapItem.IsOther), StringComparison.Ordinal) && decoded.Items.SequenceEqual(first.Items) &&
        decoded.Items[^1].IsOther && decoded.Bytes == first.Bytes, "Der Rest ist auch nach der Übertragung eindeutig.");
}

static SpaceMap VerifyMapReference(Folder root)
{
    var direct = root.Files.Select(file => new MapItem(file.Name, file.Bytes, false))
        .Concat(root.Folders.Select(folder => new MapItem(folder.Name, folder.Bytes, true))).Where(item => item.Bytes > 0)
        .OrderByDescending(item => item.Bytes).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.Name, StringComparer.Ordinal).ThenByDescending(item => item.IsFolder).ToArray();
    var expected = direct.Take(12).ToList();
    if (direct.Length > 12)
        expected.Add(new("", direct.Skip(12).Sum(item => item.Bytes), false, direct.Length - 12));
    var result = SpaceMap.Build(root, root.Name, default);
    Check(result.Items.SequenceEqual(expected) && result.Bytes == direct.Sum(item => item.Bytes) &&
        result.Items.Sum(item => item.Count) == direct.Length && result.Items.Sum(item => item.Bytes) == result.Bytes,
        "Auswahl, Restsumme, Anzahl und Gesamtsumme stimmen mit der unabhängigen Vollsortierung überein.");
    return result;
}

static void VerifySpaceMapGeometry()
{
    var equal = VerifyMapReference(MakeFolder(RootPath, [],
        Enumerable.Range(1, 12).Select(i => new DiskFile($"Gleich-{i:D2}", 1)).ToArray()));
    VerifyMapAreas(equal, 600, 600);
    Check(equal.Layout(600, 600).All(box => Math.Max(box.Width, box.Height) / Math.Min(box.Width, box.Height) <= 3.01),
        "Gleich große Einträge in einem quadratischen Fenster bilden kompakte Rechtecke.");

    var extreme = VerifyMapReference(MakeFolder(RootPath, [], [new("groß", long.MaxValue - 32),
        .. Enumerable.Range(1, 32).Select(i => new DiskFile($"Klein-{i:D2}", 1))]));
    var boundary = VerifyMapReference(MakeFolder(RootPath, [], [new("groß", long.MaxValue - 1), new("klein", 1)]));
    const long third = (long.MaxValue - 4) / 3;
    var mixed = VerifyMapReference(MakeFolder(RootPath, [], [new("A", third + 3), new("B", third),
        new("C", third), new("klein", 1)]));
    foreach (var report in new[] { equal, extreme, boundary, mixed })
    {
        foreach (var (width, height) in new (double, double)[] { (800, 260), (19, 650), (650, 19), (0.03, 0.001),
            (double.MaxValue, double.MaxValue), (double.MaxValue, 0.006), (0.006, double.MaxValue) })
            VerifyMapAreas(report, width, height);
        foreach (var (width, height) in new (double, double)[] { (0, 8), (8, 0), (-1, 8), (8, -1),
            (double.PositiveInfinity, 8), (8, double.NaN) })
        {
            var unusable = report.Layout(width, height);
            Check(unusable.Length == report.Items.Length && unusable.All(box => box == default),
                "Bei ungültiger Größe bleiben die Plätze für dieselben Einträge erhalten.");
        }
    }

    var random = new Random(125);
    for (int count = 2; count < 55; count++)
    {
        var files = Enumerable.Range(1, count)
            .Select(i => new DiskFile($"Datei-{i:D2}", random.NextInt64(1, long.MaxValue / count))).ToArray();
        VerifyMapAreas(VerifyMapReference(MakeFolder(RootPath, [], files)), random.Next(1, 700), random.Next(1, 700));
    }
}

static void VerifyMapAreas(SpaceMap report, double width, double height)
{
    var areas = report.Layout(width, height);
    Check(areas.Length == report.Items.Length && areas.SequenceEqual(report.Layout(width, height)),
        "Das Layout ist deterministisch und erhält die Indexzuordnung.");
    double covered = 0;
    for (int i = 0; i < areas.Length; i++)
    {
        var box = areas[i];
        Check(box is { X: >= 0, Y: >= 0, Width: > 0, Height: > 0 } &&
            box.X + box.Width <= width && box.Y + box.Height <= height, "Alle Rechtecke liegen innerhalb der Karte.");
        double area = (box.Width / width) * (box.Height / height);
        double expected = (double)report.Items[i].Bytes / report.Bytes;
        Check(Math.Abs(area - expected) <= expected * 1e-12, "Die Fläche ist proportional zur Bytezahl am gleichen Index.");
        covered += area;

        for (int other = 0; other < i; other++)
        {
            var prior = areas[other];
            Check(box.X + box.Width <= prior.X || prior.X + prior.Width <= box.X ||
                box.Y + box.Height <= prior.Y || prior.Y + prior.Height <= box.Y, "Die Rechtecke überschneiden sich nicht.");
        }
    }
    Check(Math.Abs(covered - 1) <= 1e-12, "Die Karte ist vollständig belegt.");
}

static void VerifyLargeSpaceMap()
{
    const int count = 1_000_000;
    const long factor = 12_345;
    var files = new DiskFile[count];
    for (int i = 0; i < files.Length; i++)
        files[i] = new("Datei", i * factor);
    var root = MakeFolder(RootPath, [MakeFolder("Ordner", [], [new("leer", 0)])], files);
    _ = SpaceMap.Build(root, RootPath, default);
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = System.Diagnostics.Stopwatch.GetTimestamp();
    var map = SpaceMap.Build(root, RootPath, default);
    double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    const long total = (count - 1L) * count / 2 * factor;
    const long included = (count - 12L + count - 1L) * 12 / 2 * factor;
    Check(map.Bytes == total && map.Items.Length == 13 &&
        map.Items.Take(12).Select(item => item.Bytes).SequenceEqual(Enumerable.Range(count - 12, 12).Reverse().Select(i => i * factor)) &&
        map.Items[^1] is { IsOther: true, Count: count - 13 } && map.Items[^1].Bytes == total - included,
        "Eine Million Geschwister ergeben die bekannten größten Größen und den vollständigen Rest.");
    Check(allocated < 4_096, "Der temporäre Speicher der Auswahl bleibt unabhängig von der Anzahl der Einträge.");
    Console.WriteLine($"   Platzverteilung mit 1.000.000 Geschwistern, {milliseconds:F1} ms und {allocated:N0} Byte temporär");
}

static void VerifyFileTypes()
{
    var nested = MakeFolder("Unterordner", [], [new(".test.TXT", 12), new("Paket.tar.gz", 7), new(".gitignore", 1)]);
    var branch = MakeFolder("Daten", [nested], [new("Text.txt", 8), new(".txt", 2), new("ohne", 3),
        new("Ende.txt.", 4), new("A.Ä", 0), new("B.ä", 2), new("a.K", 3), new("b.k", 4), new("x. 🗃 ", 5)], 2);
    var root = MakeFolder(RootPath, [MakeFolder("leer", [], [], 1), branch], [new("außen.txt", 101)], 3);
    var scope = Path.Join(RootPath, branch.Name);
    var all = FileTypes.Build(root, new(RootPath), default);
    Check(all.Rows[0] is { Extension: ".txt", FileCount: 3, Bytes: 121 } && all.Bytes == root.Bytes &&
        all.FileCount == root.FileCount && all.Skipped == 3, "Alle Zweige und der Stamm zählen zusammen.");
    var page = FileTypes.Build(root, new(scope), default);
    Check(page is { Total: 7, Skipped: 2, Missing: false, OtherBytes: 0, OtherFiles: 0 }
        && page.Bytes == branch.Bytes && page.FileCount == branch.FileCount &&
        page.Rows.Sum(r => r.Bytes) == page.Bytes && page.Rows.Sum(r => r.FileCount) == page.FileCount &&
        page.Rows.All(r => r.Fraction == (double)r.Bytes / page.Bytes), "Vollständige Summen und Anteile im Zweig.");
    Check(page.Rows[0] is { Extension: ".txt", FileCount: 2, Bytes: 20 } &&
        page.Rows[1] is { Extension: "", FileCount: 4, Bytes: 10 } &&
        page.Rows.Any(r => r is { Extension: ".ä", FileCount: 2, Bytes: 2 }), "Letzter Punkt und Großschreibung.");
    foreach (var row in page.Rows)
    {
        var result = Views.Build(root, [], "", Order.Size, true, default, filter: new(scope, ExactExtension: row.Extension),
            groupBelow: 100, groupName: "Klein");
        Check(result.Matches == row.FileCount && result.Rows.Sum(r => r.Bytes) == row.Bytes &&
            result.Rows.All(r => !r.IsFolder && !r.IsGroup), $"Passende Einzeldateien für „{row.Extension}“.");
    }
    Names(Read(root, search: "TEST", filter: new(scope, "gz", 12, ".tXt")), ".test.TXT");
    Names(Read(root, filter: new(scope, MinimumBytes: 4, ExactExtension: "")), "Ende.txt.");
    Names(Read(root, filter: new(scope, ExactExtension: ".tar.gz")));
    Names(Read(root, filter: new(scope, "tar.gz")), "Paket.tar.gz");
    Check(Read(root, filter: new(scope, "txt")).Matches == 3, "Freier Suffixfilter findet auch .txt selbst.");
    Check(FileTypes.Build(root, new(Path.Join(RootPath, "leer"), Offset: 100), default) is
        { Rows.Length: 0, Total: 0, Skipped: 1, Missing: false, Offset: 0 }, "Leerer Ordner mit Auslassung.");
    var changed = MakeFolder(RootPath, [], [new("neu.bin", 0)]);
    Check(FileTypes.Build(changed, new(scope), default) is { Rows.Length: 0, Missing: true, FileCount: 0 },
        "Ein verschwundener Ordner liefert keine Ersatzdaten aus dem Stamm.");
    Check(FileTypes.Build(changed, new(RootPath), default).Rows is [{ Extension: ".bin", Fraction: 0, FileCount: 1 }],
        "Neuer Scanstand ohne Übernahme alter Gruppen und ohne Division durch null.");
}

static void VerifyTypePages()
{
    var types = Enumerable.Range(0, 201).Select(i => (Name: $".t{i:D3}", Count: i % 3 + 1, Bytes: i % 13)).ToArray();
    var root = MakeFolder(RootPath, [], types.Reverse().SelectMany(t => Enumerable.Range(0, t.Count)
        .Select(j => new DiskFile(j + t.Name, j == 0 ? t.Bytes : 0))).ToArray());
    foreach (var order in new[] { Order.Size, Order.Files, Order.Share, Order.Name })
    foreach (var desc in new[] { false, true })
    {
        var expected = order switch
        {
            Order.Name => desc ? types.Reverse() : types,
            Order.Files => types.OrderBy(t => desc ? -t.Count : t.Count),
            _ => types.OrderBy(t => desc ? -t.Bytes : t.Bytes)
        };
        foreach (var (requested, offset) in new[] { (-1, 0), (199, 100), (int.MaxValue, 200) })
        {
            var page = FileTypes.Build(root, new(RootPath, order, desc, requested), default);
            Check(page is { Total: 201, OtherFiles: 0, OtherBytes: 0 } && page.Offset == offset &&
                page.FileCount == root.FileCount && page.Bytes == root.Bytes &&
                page.Rows.Select(r => r.Extension).SequenceEqual(expected.Skip(offset).Take(PageInfo.Limit).Select(t => t.Name)),
                $"Stabile Dateitypseiten für {order}, absteigend {desc}, Position {requested}.");
        }
    }
}

static void VerifyTypeLimits()
{
    foreach (var (limit, length) in new[] { (4096, 6), (1024, 128) })
    {
        string Key(int i) => $".t{i:D4}".PadRight(length, 'x');
        var files = Enumerable.Range(0, limit + 1).Select(i => new DiskFile("a" + Key(i), 1));
        var root = MakeFolder(RootPath, [], [.. files, new("b" + Key(0).ToUpperInvariant(), 10),
            new("c" + Key(limit), 5), new("d.neu", 0)]);
        var page = FileTypes.Build(root, new(RootPath), default);
        Check(page.Total == limit && page is { OtherFiles: 3, OtherBytes: 6, Rows.Length: 100 } &&
            page.Rows[0] is { FileCount: 2, Bytes: 11 } && page.Rows[0].Extension == Key(0) &&
            page.Rows[0].Fraction == 11.0 / root.Bytes && page.FileCount == root.FileCount && page.Bytes == root.Bytes,
            "An der Gruppen- oder Zeichengrenze bleiben bekannte Typen exakt und neue Dateien in der Restsumme.");
    }
    var key = "." + new string('x', 254);
    var longNames = MakeFolder(RootPath, [], [new("a" + key, 5), new("b" + key + "x", 6), new("c", 1)]);
    var result = FileTypes.Build(longNames, new(RootPath), default);
    Check(result is { Total: 2, OtherFiles: 1, OtherBytes: 6 } && result.Rows[0].Extension == key &&
        result.Rows.Sum(r => r.Bytes) + result.OtherBytes == result.Bytes, "Überlange Endungen nicht abschneiden.");
    var invalid = MakeFolder(RootPath, [], [new("a.\ud800", 4), new("b.\udc00", 3), new("c.\ufffd", 2)]);
    var transfer = FileTypes.Build(invalid, new(RootPath), default);
    Check(transfer is { Rows: [{ Extension: ".\ufffd", FileCount: 1 }], OtherFiles: 2, OtherBytes: 7 },
        "Einzelne Surrogate würden bei der Übertragung mit dem Ersatzzeichen zusammenfallen.");
    var filesOfOneType = new DiskFile[1_000_000];
    Array.Fill(filesOfOneType, new("a.DAT", 10_000));
    var large = MakeFolder(RootPath, [], filesOfOneType);
    var before = GC.GetAllocatedBytesForCurrentThread();
    var full = FileTypes.Build(large, new(RootPath), default);
    Check(GC.GetAllocatedBytesForCurrentThread() - before < 100_000 &&
        full.Rows is [{ Extension: ".dat", FileCount: 1_000_000, Bytes: 10_000_000_000, Fraction: 1 }],
        "Eine Million Dateien ohne Speicherbedarf pro Treffer.");
    var matches = Read(large, filter: new(RootPath, ExactExtension: ".dat"));
    Check(matches.Matches == full.FileCount && matches.Rows.Length == 1000, "Exakte Trefferzahl vor der Anzeigegrenze.");
}

static void VerifyComparison()
{
    const long gb = 1L << 30;
    var request = new CompareRequest(1, Path.Join(RootPath, "Archiv"));
    var comparison = new FolderComparison();
    static Folder Branch(string name, long bytes) => MakeFolder(name, [], [new("Datei", bytes)]);
    static Snapshot Sample(Folder[] children, params DiskFile[] files) =>
        new(MakeFolder(RootPath, [Branch("Archiv-alt", 0), MakeFolder("Archiv", children, files)], []), false, true);

    var initial = Sample([Branch("A", 0), Branch("a", 0), Branch("Alt", 6 * gb), MakeFolder("Build", [], [])]);
    var start = comparison.Build(initial, request, default);
    Check(start is { Issue: CompareIssue.None, Incomplete: false, Change: 0, Total: 4 } && start.Started != default &&
        start.Rows.All(r => r.Change == 0 && !r.IsRemoved && !r.IsNew), "Ausgangswerte des ausgewählten Ordners.");
    var changed = Sample([Branch("a", 0), Branch("A", 0), MakeFolder("Build", [Branch("Daten", 8 * gb)], [])]);
    var result = comparison.Build(changed, request, default);
    Check(result.Started == start.Started && result.Change == 2 * gb && result.Rows is
        [{ Name: "Build", Before: 0, Now: 8 * gb, IsNew: false }, { Name: "A" }, { Name: "a" },
         { Name: "Alt", Before: 6 * gb, Now: 0, IsRemoved: true }],
        "Zuwachs um 8 GiB und Wegfall von 6 GiB einschließlich Unterordnern ergeben +2 GiB.");
    var sorted = comparison.Build(changed, request with { Descending = false }, default);
    Check(sorted.Rows.Select(r => r.Name).SequenceEqual(["Alt", "A", "a", "Build"]) &&
        sorted.Rows.Sum(r => r.Change) == result.Change, "Vorzeichen und stabile Reihenfolge bei Gleichstand.");

    var renamed = Sample([Branch("alt", 6 * gb), Branch("a", 0), Branch("A", 0), Branch("Build", 0)], new DiskFile("leer", 0));
    var rows = comparison.Build(renamed, request, default).Rows;
    Check(rows is [{ Name: "alt", IsNew: true }, { IsFiles: true, IsNew: true, Change: 0 },
        { Name: "A" }, { Name: "a" }, { Name: "Build" }, { Name: "Alt", IsRemoved: true }],
        "Geänderte Großschreibung zählt als Umbenennung. Nullbyte-Dateien sind sichtbar.");
    var restored = comparison.Build(Sample([Branch("Alt", gb)]), request, default);
    Check(restored.Rows[^1] is { Name: "Alt", IsNew: false, IsRemoved: false, Change: -5 * gb },
        "Ein erneut angelegter Ordner wird mit dem ursprünglichen Namen verglichen.");

    request = request with { Id = 2 };
    Check(comparison.Build(renamed, request, default).Change == 0, "Neuer Start setzt den Vergleich zurück.");
    Check(comparison.Build(initial, request, default).Rows.Single(r => r.IsFiles) is { IsRemoved: true, Change: 0 },
        "Die letzte Nullbyte-Datei ist verschwunden.");
    var full = Sample([], new DiskFile("eins", long.MaxValue - 1), new DiskFile("zwei", 1));
    Check(comparison.Build(full, request, default).Rows[0] is { IsFiles: true, Change: long.MaxValue },
        "Die Dateizeile fasst auch sehr große Werte zusammen.");
    var other = new FolderComparison();
    Check(other.Build(full, request, default) is { Change: 0, Total: 1 } &&
        other.Build(Sample([]), request, default).Change == -long.MaxValue, "Unabhängiger Vergleich im zweiten Fenster.");
    request = request with { Scope = RootPath };
    Check(comparison.Build(initial, request, default) is { Total: 2, Change: 0 }, "Zielwechsel mit derselben ID.");
}

static void VerifyComparisonIssues()
{
    var model = new FolderComparison();
    var request = new CompareRequest(1, Path.Join(RootPath, "Ziel"));
    static Snapshot Sample(Folder[] folders, DiskFile[] files, int skipped = 0) =>
        new(MakeFolder(RootPath, [MakeFolder("Ziel", folders, files, skipped)], [], skipped), false, true);
    var empty = Sample([], []);
    var absent = new Snapshot(MakeFolder(RootPath, [], []), false, true);
    var start = default(DateTimeOffset);
    for (int attempt = 0; attempt < 2; attempt++)
    {
        foreach (var (snapshot, issue) in new[]
        {
            (empty with { Scanning = true }, CompareIssue.Scanning),
            (empty with { Watching = false }, CompareIssue.Offline),
            (empty with { Error = "ScanOverflow" }, CompareIssue.Offline),
            (empty with { Error = "ScanDenied" }, CompareIssue.Offline),
            (empty with { Error = "PathMissing", Watching = false }, CompareIssue.Missing),
            (absent, CompareIssue.Missing)
        })
        {
            var page = model.Build(snapshot, request, default);
            Check(page.Issue == issue && page.Started == start && page is { Rows.Length: 0, Change: null, Incomplete: true },
                "Während Scan, Ausfall oder fehlendem Ziel keinen Ausgangswert und keine Löschungen vortäuschen.");
        }
        var valid = model.Build(Sample([], [new("Beispiel", 7 + attempt)]), request, default);
        Check(valid.Started != default && valid.Change == attempt && (attempt == 0 || valid.Started == start),
            "Der erste gültige Stand gilt auch nach einer Unterbrechung.");
        start = valid.Started;
    }

    var denied = MakeFolder("Lücke", [], [], 1);
    var folder = MakeFolder("Vollständig", [], [new("Datei", 9)]);
    var partial = Sample([denied, folder], [new("Datei", 5)], 1);
    var complete = Sample([folder, MakeFolder("Lücke", [], [])], [new("Datei", 3)]);
    foreach (var descending in new[] { false, true })
    {
        var result = model.Build(partial, request with { Descending = descending }, default);
        Check(result is { Change: null, Incomplete: true } && result.Rows[^1] is { Name: "Lücke", Now: null, Change: null } &&
            result.Rows.Single(r => r.IsFiles).Change == -2 && result.Rows.Single(r => r.Name == folder.Name).Change == 9,
            "Ein unvollständiger Zweig beeinflusst weder direkte Dateien noch bekannte Nachbarordner.");
    }
    request = request with { Id = 2 };
    model.Build(partial, request, default);
    Check(model.Build(complete, request, default).Rows[^1] is { Before: null, Now: 0, Change: null },
        "Auch ein unvollständiger Ausgangswert bleibt unbekannt.");
    var unreadable = Sample([], [], 1);
    Check(model.Build(unreadable, request, default).Rows.All(r => !r.IsRemoved && r.Now == null),
        "Bei fehlender Leseberechtigung keine Löschungen annehmen.");
    request = request with { Id = 3 };
    model.Build(unreadable, request, default);
    Check(model.Build(complete, request, default).Rows.All(r => !r.IsNew && r.Before == null),
        "Bei ursprünglich fehlender Leseberechtigung keine Zugänge annehmen.");
    Check(model.Build(Sample([], [new("sichtbar", 1)], 1), request, default).Rows is [{ IsFiles: true, Now: null }],
        "Bei direkten Lücken ist auch die Dateisumme unbekannt.");
    Check(model.Build(empty, request with { Id = 4, Offset = int.MaxValue }, default) is
        { Change: 0, Offset: 0, Total: 0, Rows.Length: 0, Incomplete: false }, "Leerer Ordner ohne künstliche Dateizeile.");
}

static void VerifyComparisonPages()
{
    var model = new FolderComparison();
    var request = new CompareRequest(1, RootPath);
    var empty = new Snapshot(MakeFolder(RootPath, [], []), false, true);
    var children = Enumerable.Range(1, 100_001)
        .Select(i => new Folder($"Ordner {i:D6}", [], [new("Datei", i)], i, 1, 0)).ToArray();
    var tooLarge = new Snapshot(MakeFolder(RootPath, children, []), false, true);
    var limit = new Snapshot(MakeFolder(RootPath, children[..100_000], []), false, true);
    var smaller = new Snapshot(MakeFolder(RootPath, children[..201], []), false, true);
    Check(model.Build(tooLarge, request, default) is { Issue: CompareIssue.TooLarge, Rows.Length: 0 },
        "Zu breite Ebene bereits vor der Erfassung erkennen.");
    var first = model.Build(empty, request, default);
    foreach (var descending in new[] { false, true })
    {
        foreach (int offset in new[] { -1, 100, int.MaxValue })
        {
            var result = model.Build(smaller, request with { Offset = offset, Descending = descending }, default);
            int expected = Math.Clamp(offset, 0, 200);
            var sizes = Enumerable.Range(1, 201).Select(i => descending ? 202L - i : i);
            Check(result.Offset == expected && result.Total == 201 && result.Started == first.Started &&
                result.Rows.Select(r => r.Change!.Value).SequenceEqual(sizes.Skip(expected).Take(PageInfo.Limit)),
                "Vergleichsseite und Sortierung über alle Seiten hinweg.");
        }
    }

    var baseline = model.Build(limit, request with { Id = 2 }, default);
    Check(baseline is { Total: 100_000, Rows.Length: 100, Change: 0 }, "Grenze vollständig nutzbar.");
    request = request with { Id = 2, Offset = int.MaxValue };
    Check(model.Build(tooLarge, request, default).Issue == CompareIssue.TooLarge, "Überlastung nach Vergleichsstart.");
    using var canceled = new CancellationTokenSource();
    using var started = new ManualResetEventSlim();
    var work = Task.Factory.StartNew(() =>
    {
        started.Set();
        return model.Build(limit, request, canceled.Token);
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    Check(started.Wait(TimeSpan.FromSeconds(5)), "Großer Vergleich startet.");
    canceled.Cancel();
    ExpectCanceled(() => work.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), canceled.Token);
    ExpectCanceled(() => model.Build(empty, request, canceled.Token), canceled.Token);
    var last = model.Build(empty, request, default);
    Check(last.Started == baseline.Started && last.Change == -limit.Root.Bytes && last.Offset == 99_900 &&
        last.Rows.Length == 100 && last.Rows[^1] is { Change: -100_000, IsRemoved: true },
        "Abbruch und Überlastung verändern den Ausgangswert nicht.");
}

static void VerifyPageReuse()
{
    var files = Enumerable.Range(1, 10_000).Select(i => new DiskFile($"{i:D5}", i)).ToArray();
    var nested = MakeFolder("Bilder", [], [new("Foto", 20_000)]);
    var root = MakeFolder(RootPath, [nested], files);
    var folderPath = Path.Join(RootPath, nested.Name);
    var closed = Read(root, Order.Size, true);
    var opened = Read(root, Order.Size, true, expanded: [folderPath]);
    Check(!closed.Rows[1].Expanded && opened.Rows[1].Expanded &&
        opened.Rows[2].FullPath == Path.Join(folderPath, "Foto"), "Aufklappzustand bleibt aktuell");
    var changed = MakeFolder(RootPath, [MakeFolder("Bilder", [], [new("Film", 30_000)])], files);
    Check(Read(changed, Order.Size, true, expanded: [folderPath]).Rows[2].Name == "Film", "Neuer Scanstand");

    var page = new Dictionary<string, int> { [RootPath] = 5000 };
    View Middle() => Views.Build(root, [], "", Order.Size, true, default, page);
    var first = Middle();
    var before = GC.GetAllocatedBytesForCurrentThread();
    var again = Middle();
    Check(GC.GetAllocatedBytesForCurrentThread() - before < 60_000 && again.Rows.SequenceEqual(first.Rows),
        "Mittlere Seite ohne erneute Sortierliste");
    foreach (int offset in new[] { 5100, 5200 })
    {
        page[RootPath] = offset;
        Check(Middle().Rows[1].Bytes == 10_001 - offset, "Andere Seite");
        page[RootPath] = 5000;
        before = GC.GetAllocatedBytesForCurrentThread();
        var back = Middle();
        Check(GC.GetAllocatedBytesForCurrentThread() - before < 60_000 && back.Rows.SequenceEqual(first.Rows),
            "Rückkehr zur zuletzt benutzten Seite nach Wechsel zwischen drei Seiten");
    }
    var canceled = new CancellationToken(true);
    ExpectCanceled(() => Views.Build(root, [], "", Order.Size, true, canceled, page), canceled);
    Parallel.For(0, 30, new() { MaxDegreeOfParallelism = 4 }, i =>
    {
        bool desc = i % 2 == 0;
        var order = i % 3 == 0 ? Order.Name : Order.Size;
        int offset = i % 5 * 100;
        var rows = Views.Build(root, [], "", order, desc, default,
            new Dictionary<string, int> { [RootPath] = offset }).Rows;
        Check(rows[1].Bytes == (desc ? (offset == 0 ? 20_000 : 10_001 - offset) : offset + 1),
            "Paralleler Seiten- oder Sortierwechsel");
    });
    View Grouped(long threshold, string label, HashSet<string> expanded) =>
        Views.Build(root, expanded, "", Order.Size, true, default, groupBelow: threshold, groupName: label);
    var group = Grouped(11_000, "Alle", []).Rows.Single(r => r.IsGroup);
    var inner = Grouped(11_000, "Alle", [group.Key]);
    Check(inner.Rows[2].Bytes == 10_000 && inner.Rows.SequenceEqual(Grouped(11_000, "Alle", [group.Key]).Rows),
        "Unveränderte Gruppenseite");
    var next = Views.Build(root, [group.Key], "", Order.Size, true, default,
        new Dictionary<string, int> { [group.Key] = 100 }, groupBelow: 11_000, groupName: "Alle");
    Check(next.Rows[2].Bytes == 9900 && Grouped(11_000, "Alle", [group.Key]).Rows.SequenceEqual(inner.Rows),
        "Zurück zur ersten Gruppenseite");
    var other = Grouped(5001, "Klein", [group.Key]);
    Check(other.Rows[1] is { IsGroup: true, Name: "Klein", FileCount: 5000 } &&
        other.Rows[3].Bytes == 5000, "Geänderte Gruppierung");
    Check(Grouped(5001, "Small", [group.Key]).Rows[1].Name == "Small", "Neue Sprache");
    Check(!Read(root).Rows.Any(row => row.IsGroup), "Gruppierung entfernt");
    var old = DiscardTree();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    Check(!old.IsAlive, "Seiten halten alte Scanstände nicht fest");

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference DiscardTree()
    {
        var old = MakeFolder(RootPath, [], Enumerable.Repeat(new DiskFile("Wert", 1), 9000).ToArray());
        Read(old);
        Views.Build(old, [], "", Order.Name, false, default, new Dictionary<string, int> { [RootPath] = 100 });
        return new WeakReference(old);
    }
}

static void VerifyWide()
{
    var million = new DiskFile[1_000_017];
    for (int i = 0; i < million.Length; i++) million[i] = new("Probe", i);
    var wide = MakeFolder(RootPath, [], million);
    bool sortedMiddle = false;
    foreach (var offset in new[] { 0, 500_000, 1_000_000, 500_000, 1_000_000, 500_000 })
    {
        var request = new Dictionary<string, int> { [RootPath] = offset };
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Views.Build(wide, [], "", Order.Size, true, default, request);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(allocated < (offset == 500_000 && !sortedMiddle ? 18_000_000 : 100_000), $"Seitenspeicher {offset}: {allocated}");
        sortedMiddle |= offset == 500_000;
        Check(result.Rows.Length == (offset == 1_000_000 ? 18 : 101) &&
            result.Rows.Skip(1).Select((row, i) => row.Bytes == million.Length - offset - i - 1).All(ok => ok) &&
            result.Rows[0].Page!.OtherBytes + result.Rows.Sum(r => r.Bytes) == wide.Bytes, "Seitensumme und Restseite");
    }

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
            var target = Path.Join(root.Name, folders[777].Name);
            var pages = Views.LocateFolder(root, target, order, descending, default)!;
            int rank = reference.TakeWhile(r => r.Name != folders[777].Name).Count();
            var jump = Views.Build(root, [.. pages.Keys], "", order, descending, default, pages);
            Check(pages.Count == 1 && pages[root.Name] == rank / PageInfo.Limit * PageInfo.Limit &&
                jump.Rows[1 + rank % PageInfo.Limit] is { IsFolder: true, Expanded: false } row && row.FullPath == target,
                $"Ordnersprung unter {all.Length} Einträgen ({order}, absteigend {descending}).");

            var page = Read(root, order, descending);
            Check(page.Rows.Length == 101 && page.Rows.Skip(1).Select(r => r.Name).SequenceEqual(reference.Take(100).Select(r => r.Name)),
                "Die erste Seite stimmt mit der Referenz überein.");
            Check(search.Matches == all.Length && search.Rows.Length == 1000,
                "Trefferzahl und Listenlimit sind unabhängig voneinander.");
            Check(search.Rows.Select(row => row.Name).SequenceEqual(reference.Take(1000).Select(row => row.Name)),
                $"Die besten Treffer stimmen mit der Referenz überein ({order}, absteigend {descending}).");
            foreach (var offset in new[] { 100, 3900, 4000, all.Length / 2, all.Length - PageInfo.Limit })
            {
                var requested = new Dictionary<string, int> { [root.Name] = offset };
                var result = Views.Build(root, [], "", order, descending, default, requested);
                Check(result.Rows[0].Page?.Offset == offset &&
                    result.Rows.Skip(1).Select(row => row.Name).SequenceEqual(reference.Skip(offset).Take(PageInfo.Limit).Select(row => row.Name)),
                    $"Die Seite ab {offset} stimmt mit der Referenz überein ({order}, absteigend {descending}).");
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

static void VerifyLocateFolder()
{
    var files = Enumerable.Range(1, 200).Select(i => new DiskFile($"{i:D3}", 0)).ToArray();
    var target = MakeFolder("Ziel", [], [new("leer", 0)], 1);
    var parent = MakeFolder("Archiv", [target with { Name = "ziel" }, target], files[..99], 2);
    foreach (var path in new[] { RootPath, @"C:\", @"\\Server\Freigabe" })
    {
        var root = MakeFolder(path, [MakeFolder("Archiv-alt", [], []), parent], files, 2);
        var branch = Path.Join(path, parent.Name);
        Check(Views.LocateFolder(root, path, Order.Name, false, default) is { Count: 0 },
            "Für den Stamm wird kein Ordner aufgeklappt.");
        foreach (var (name, offset) in new[] { ("Ziel", 0), ("ziel", 100) })
        {
            var scope = Path.Join(branch, name);
            var pages = Views.LocateFolder(root, scope, Order.Share, true, default)!;
            var tree = Views.Build(root, [.. pages.Keys], "", Order.Share, true, default, pages);
            Check(pages.Count == 2 && pages[path] == 200 && pages[branch] == offset &&
                tree.Rows.Single(r => r.FullPath == branch).Expanded &&
                tree.Rows.Single(r => r.FullPath == scope) is { Depth: 1, Expanded: false, HasChildren: true },
                "Gleiche Anteile bei 0 Byte, exakte Schreibweise auf Platz 100 und 101, nur Vorfahren öffnen.");
        }
        foreach (var invalid in new[] { "", path + @"-alt\Archiv", branch + @"\ZIEL", branch + @"\001",
            branch + @"\Ziel\leer", branch + @"\..\Archiv", branch + @"-alt\Ziel", branch + @"\Ziel\" })
            Check(Views.LocateFolder(root, invalid, Order.Size, false, default) == null,
                $"Kein Sprung zu einer Datei oder einem fehlenden oder fremden Ordner ({invalid}).");
    }
}

static void VerifyLocateFile()
{
    const string label = "Dateien";
    foreach (var path in new[] { RootPath, RootPath + "\\", @"C:\", @"\\Server\Freigabe", @"\\Server\Freigabe\" })
    {
        var root = MakeFolder(path, [MakeFolder("Ordner", [], [])], [new("leer", 0)]);
        var file = Path.Join(path, "leer");
        var pages = Views.LocateEntry(root, file, false, Order.Size, true, default, 1, label)!;
        Check(pages.Count == 1 && pages[path] == 0 &&
            Views.Build(root, [.. pages.Keys], "", Order.Size, true, default, pages, groupBelow: 1, groupName: label)
                .Rows.Single(r => r.FullPath == file) is { IsFolder: false, Depth: 0 },
            "Ein kleiner Treffer direkt im Stamm bleibt sichtbar.");
        foreach (var invalid in new[] { "", path, "leer", Path.Join(path, "Ordner"), Path.Join(path, "LEER"),
            Path.Join(path, "fehlt"), file + "\\", Path.Join(path, @"..\leer"), Path.Join(path, "falsch/leer"),
            Path.Join(path, "Ordner", "leer"), path + @"-alt\leer", Path.TrimEndingDirectorySeparator(path) + @"\\leer" })
            Check(Views.LocateEntry(root, invalid, false, Order.Size, true, default) == null,
                "Falsche Pfade, Schreibweisen und geänderte Eintragsarten ablehnen.");
        Check(Views.LocateEntry(root, file, true, Order.Size, true, default) == null, "Kein Dateitreffer für Ordner.");
    }

    var others = Enumerable.Range(1, 202).Select(i => new DiskFile($"{i:D3}.bin", 10 + i % 2)).ToArray();
    foreach (var count in new[] { 0, 1, 2, 99, 100, 101, 305 })
    {
        var files = Enumerable.Range(0, count).Select(i => new DiskFile($"Ä{i:D3}", i % 7)).ToArray();
        var branch = MakeFolder("Zweig", [MakeFolder(label, [], [])], [.. others, .. files]);
        var parent = MakeFolder("Archiv", [branch, branch with { Name = "Nachbar" }], others);
        var root = MakeFolder(RootPath, [parent], others);
        var path = Path.Join(RootPath, parent.Name, branch.Name);
        foreach (var order in Enum.GetValues<Order>())
        foreach (var desc in new[] { false, true })
        foreach (var below in new[] { 0, 10 })
        {
            foreach (var file in files.Take(1).Concat(files.Skip(98).Take(3)).Concat(files.TakeLast(1))
                .Append(others[100]).Distinct())
            {
                var full = Path.Join(path, file.Name);
                var pages = Views.LocateEntry(root, full, false, order, desc, default, below, label)!;
                var tree = Views.Build(root, [.. pages.Keys], "", order, desc, default, pages,
                    groupBelow: below, groupName: label);
                bool grouped = file.Bytes < below && files.Length >= 2;
                var target = tree.Rows.Single(r => r.FullPath == full);
                Check(!target.IsFolder && target.Bytes == file.Bytes && target.Depth == (grouped ? 3 : 2) &&
                    pages.Count == target.Depth + 1 && pages.ContainsKey("\0" + path) == grouped &&
                    tree.Rows.All(r => r.Name != "Nachbar" || !r.Expanded),
                    $"Falscher Dateisprung bei {count}, {order}, {desc}, {below}.");
            }
        }
    }
}

static void VerifyGroups()
{
    const string label = "Kleine Dateien";
    var sub = MakeFolder(label, [], [new("leer", 0), new("leer2", 0)], 2);
    var root = MakeFolder(RootPath, [sub], [new("a.dat", 2), new("b.dat", 8), new("c.dat", 10)], 3);
    var subPath = Path.Join(RootPath, label);
    View Grouped(long below, HashSet<string>? open = null) =>
        Views.Build(root, open ?? [], "", Order.Name, false, default, groupBelow: below, groupName: label);

    foreach (var below in new long[] { -1, 0, 1, 8 })
        Check(Grouped(below).Rows.SequenceEqual(Read(root).Rows), "Keine oder nur eine kleine Datei bleibt einzeln.");
    var tree = Grouped(10);
    Check(tree.Rows is [{ Name: "c.dat", Bytes: 10 }, { IsFolder: true, Skipped: 2 },
        { Name: label, FullPath: "", IsFolder: false, FileCount: 2, Bytes: 10, Skipped: 0, Fraction: 0.5,
            GroupParent: RootPath, Expanded: false, HasChildren: true }], "Grenze, Summen, Anteil und Auslassungen.");
    var group = tree.Rows[^1];
    Check(group.IsGroup && group.Key == "\0" + RootPath && tree.Rows[1].Key == subPath,
        "Der Schlüssel eines gleichnamigen Ordners bleibt unabhängig.");
    var json = System.Text.Json.JsonSerializer.Serialize(group);
    Check(!json.Contains("\"Key\"") && !json.Contains("\"IsGroup\"") &&
        System.Text.Json.JsonSerializer.Deserialize<Row>(json) == group, "Gruppenschlüssel wird lokal abgeleitet.");
    var expanded = Grouped(10, [subPath, group.Key.ToLowerInvariant(), "\0" + subPath]);
    Check(expanded.Rows is [_, { Expanded: true }, { IsGroup: true, Depth: 1, Fraction: 0, Expanded: true },
        { Depth: 2, Fraction: 0 }, { Depth: 2, Fraction: 0 }, { IsGroup: true, Expanded: true },
        { Depth: 1, Fraction: 0.2 }, { Depth: 1, Fraction: 0.8 }], "Getrennte Gruppen mit eigenen Anteilen.");
    var real = expanded.Rows.Where(r => !r.IsGroup).OrderBy(r => r.Key);
    var original = Read(root, expanded: [subPath]).Rows.OrderBy(r => r.Key);
    Check(real.Select(r => (r.FullPath, r.Bytes, r.FileCount)).SequenceEqual(
        original.Select(r => (r.FullPath, r.Bytes, r.FileCount))), "Alle echten Pfade bleiben einmal erhalten.");
    Check(!System.Text.Json.JsonSerializer.Serialize(tree.Rows[0]).Contains("GroupParent"),
        "Echte Dateien benötigen kein zusätzliches Feld.");
    Check(Grouped(11).Rows.Single(r => r.IsGroup) is { FileCount: 3, Bytes: 20, Fraction: 1 },
        "Eine höhere Grenze nimmt die bislang einzelne Datei auf.");
    var sameFile = MakeFolder(RootPath, [], [new(label, 10), new("a", 5), new("b", 5)]);
    Check(Views.Build(sameFile, [group.Key], "", Order.Size, true, default, groupBelow: 10, groupName: label).Rows
        is [{ Name: label, IsGroup: false }, { Name: label, IsGroup: true }, { Name: "a" }, { Name: "b" }],
        "Auch bei gleichem Dateinamen und gleicher Größe steht der echte Eintrag zuerst.");

    foreach (var (search, filter) in new (string, FileFilter?)[] { (".dat", null), (label, null), ("", new(RootPath)) })
    {
        var result = Views.Build(root, [], search, Order.Name, false, default, filter: filter, groupBelow: 10, groupName: label);
        Check(result.Rows.SequenceEqual(Read(root, search: search, filter: filter).Rows),
            "Suche und größte Dateien zeigen die echten Treffer.");
    }
}

static void VerifyGroupPages()
{
    const string key = "\0" + RootPath;
    var large = Enumerable.Range(0, 100).Select(i => new DiskFile($"A{i:D3}", 300)).ToArray();
    var small = Enumerable.Range(0, 301).Select(i => new DiskFile($"B{i:D3}", i % 23)).ToArray();
    var root = MakeFolder(RootPath, [], [.. large, .. small.Reverse()]);
    var pages = new Dictionary<string, int> { [RootPath] = 100 };
    View Page(Folder folder, Order order, bool desc) =>
        Views.Build(folder, [key], "", order, desc, default, pages, groupBelow: 300, groupName: "Z");
    foreach (var order in Enum.GetValues<Order>())
    foreach (var desc in new[] { false, true })
    {
        // Die Gruppe ist größer als jede einzelne Datei und steht bei gleichem Wert alphabetisch am Ende.
        pages[RootPath] = desc && order != Order.Skipped ? 0 : 100;
        var expected = order switch
        {
            Order.Size or Order.Share => desc ? small.OrderByDescending(f => f.Bytes) : small.OrderBy(f => f.Bytes),
            Order.Name when desc => small.Reverse(),
            _ => small
        };
        var seen = new List<string>();
        for (int i = 0; i < small.Length; i += PageInfo.Limit)
        {
            pages[key] = i;
            var rows = Page(root, order, desc).Rows;
            var outer = rows[0].Page!;
            var inner = rows.Single(r => r.Page?.Parent == key).Page!;
            var files = rows.Where(r => r.Depth == 1 && r.Page == null).ToArray();
            Check(outer is { Parent: RootPath, Total: 101, FilesOnly: false } && outer.Offset == pages[RootPath] &&
                outer.OtherBytes + rows.Where(r => r.Depth == 0).Sum(r => r.Bytes) == root.Bytes,
                "Sammelzeile zählt vor dem Blättern einmal.");
            Check(inner is { Total: 301, FilesOnly: true } && inner.Offset == i &&
                inner.OtherBytes + files.Sum(r => r.Bytes) == small.Sum(f => f.Bytes), "Unabhängige Gruppenseiten.");
            seen.AddRange(files.Select(r => r.FullPath));
        }
        Check(seen.SequenceEqual(expected.Select(f => Path.Join(RootPath, f.Name))),
            $"Vollständige Gruppenseiten ({order}, absteigend {desc}).");
    }
    pages[RootPath] = pages[key] = int.MaxValue;
    foreach (var count in new[] { 201, 200, 101, 100, 99, 2, 1, 0 })
    {
        var changed = MakeFolder(RootPath, [], [.. large[..99], .. small[..count]]);
        var rows = Page(changed, Order.Name, false).Rows;
        Check(rows.Count(r => r.IsGroup) == (count >= 2 ? 1 : 0) && rows.Count(r => r.Page != null) == (count > 100 ? 1 : 0)
            && rows.Count(r => r.Depth == 0) == 99 + Math.Min(count, 1), "Wegfall der Elternseite und der Gruppe.");
        Check(count == 0 || rows[^1].Name == small[count - 1].Name, "Nach Wegfall einer Seite bleibt die letzte Datei sichtbar.");
    }
}

static void VerifyGroupLocation()
{
    var middle = MakeFolder("M", [], [new("a", 5), new("b", 5)]);
    var folders = Enumerable.Range(0, 99).SelectMany(i => new[] { middle with { Name = $"A{i}" },
        middle with { Name = $"Z{i}" } }).Append(middle).ToArray();
    var root = MakeFolder(RootPath, folders, middle.Files);
    foreach (var order in Enum.GetValues<Order>())
    foreach (var desc in new[] { false, true })
    {
        var path = Path.Join(RootPath, "M");
        var pages = Views.LocateFolder(root, path, order, desc, default, 10, "M")!;
        var first = Views.Build(root, [], "", order, desc, default, pages, groupBelow: 10, groupName: "M");
        Check(pages[RootPath] == 0 && first.Rows[^1].FullPath == path, "Echter Ordner bei Gleichstand auf Platz 100.");
        pages[RootPath] = 100;
        var second = Views.Build(root, [], "", order, desc, default, pages, groupBelow: 10, groupName: "M");
        Check(second.Rows[1].IsGroup, "Gleichnamige Gruppe auf Platz 101.");
        var label = order == Order.Name && desc ? "N" : "L";
        pages = Views.LocateFolder(root, path, order, desc, default, 10, label)!;
        var jump = Views.Build(root, [], "", order, desc, default, pages, groupBelow: 10, groupName: label);
        Check(pages[RootPath] == 100 && jump.Rows[1].FullPath == path,
            "Die vorangestellte Gruppe verschiebt den Zielordner auf Seite zwei.");
    }
}

static void VerifyLargeGroup()
{
    var files = new DiskFile[1_000_000];
    for (int i = 0; i < files.Length; i++)
        files[i] = new($"Datei-{i}", i);
    var root = MakeFolder(RootPath, [], files);
    var before = GC.GetAllocatedBytesForCurrentThread();
    var closed = Views.Build(root, [], "", Order.Size, true, default, groupBelow: files.Length, groupName: "Alle");
    Check(closed.Rows is [{ FileCount: 1_000_000, Bytes: 499_999_500_000 }], "Große Gruppe mit 64-Bit-Summe.");
    var key = closed.Rows[0].Key;
    foreach (var offset in new[] { 0, 999_900 })
    {
        var rows = Views.Build(root, [key], "", Order.Size, true, default, new Dictionary<string, int> { [key] = offset },
            groupBelow: files.Length, groupName: "Alle").Rows;
        Check(rows.Length == 102 && rows[2].Bytes == 999_999 - offset && rows[^1].Bytes == 999_900 - offset,
            "Erste und letzte Seite einer Million Dateien.");
    }
    var pages = Views.LocateEntry(root, Path.Join(RootPath, files[^1].Name), false, Order.Size, false, default,
        files.Length, "Alle")!;
    Check(pages[RootPath] == 0 && pages[key] == 999_900, "Direkter Sprung zur letzten Gruppenseite.");
    Check(GC.GetAllocatedBytesForCurrentThread() - before < 1_000_000, "Keine zweite vollständige Dateiliste.");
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
    var pages = Views.LocateFolder(root, path, Order.Name, false, default)!;
    var jump = Views.Build(root, [.. pages.Keys], "", Order.Name, false, default, pages);
    Check(pages.Count == depth && pages.Values.All(offset => offset == 0) &&
        jump.Rows.Length == depth && jump.Rows[^1].FullPath == path, "Sprung zum tiefsten Ordner ohne Aufklappen.");
    var comparison = new FolderComparison().Build(new(root, false, true), new(1, path), default);
    Check(comparison.Rows is [{ IsFiles: true, Now: 27 }], "Vergleich am tiefsten Pfad.");
    var expected = Path.Join(path, "Katze.dat");
    Check(expected.Length > 260, "Testpfad überschreitet MAX_PATH.");
    var tree = Read(root, expanded: expanded);
    Check(tree.Rows.Length == depth + 1 && tree.Rows[^1].Depth == depth && tree.Rows[^1].FullPath == expected,
        "Tiefste sichtbare Datei bleibt erreichbar.");
    var grouped = MakeFolder("Ebene", [], [new("Katze.dat", 27), new("leer", 0)]);
    for (var index = 1; index < depth; index++)
        grouped = MakeFolder("Ebene", [grouped], []);
    var groupedTree = Views.Build(MakeFolder(RootPath, [grouped], []), [.. expanded, "\0" + path], "",
        Order.Name, false, default, groupBelow: 28, groupName: "Gruppe");
    Check(groupedTree.Rows[^3].GroupParent == path && groupedTree.Rows[^2].FullPath == expected &&
        groupedTree.Rows[^2].Depth == depth + 1, "Geöffnete Gruppe am Ende eines tiefen Baums.");
    var deepPages = Views.LocateEntry(MakeFolder(RootPath, [grouped], []), expected, false,
        Order.Name, false, default, 28, "Gruppe")!;
    Check(deepPages.Count == depth + 2 && deepPages.ContainsKey("\0" + path), "Gruppierte Datei in Ebene 1200.");
    var search = Read(root, search: "Katze");
    Check(search.Rows is [{ Depth: 0, Bytes: 27, Fraction: 1 }] && search.Rows[0].FullPath == expected,
        "Globale Suche findet die Datei auch im geschlossenen tiefen Baum.");
    foreach (var scope in new[] { RootPath, path })
    {
        Check(Read(root, filter: new(scope)).Rows.Single().FullPath == expected,
            "Auch bei tiefem Startordner bleibt der vollständige Pfad erhalten.");
        var page = FileTypes.Build(root, new(scope), default);
        Check(page.Rows is [{ Extension: ".dat", Bytes: 27 }] &&
            Read(root, filter: new(scope, ExactExtension: ".dat")).Rows.Single().FullPath == expected,
            "Dateityp und Einzeldatei im tiefen Baum.");
    }
}

static void VerifyBookmarks()
{
    foreach (string rootName in new[] { RootPath, @"C:\", @"\\Server\Freigabe", @"\\Server\Freigabe\" })
    {
        var sub = MakeFolder("Unterordner", [], [new("Katze.bin", 19)], skipped: 1);
        var parent = MakeFolder("Äste", [sub], [new("leer", 0), new("Katze.bin", 13)], skipped: 1);
        var sibling = MakeFolder("Äste-alt", [], [new("Katze.bin", 23)]);
        var otherCase = MakeFolder("äste", [], [new("Katze.bin", 27)]);
        var root = MakeFolder(rootName, [parent, sibling, otherCase], [new("Katze.bin", 31)], skipped: 1);

        var rootTarget = new TreeTarget(rootName, true);
        var parentTarget = new TreeTarget(Path.Join(rootName, parent.Name), true);
        var subTarget = new TreeTarget(Path.Join(parentTarget.Path, sub.Name), true);
        var directFile = new TreeTarget(Path.Join(parentTarget.Path, "Katze.bin"), false);
        var subFile = new TreeTarget(Path.Join(subTarget.Path, "Katze.bin"), false);
        var siblingFile = new TreeTarget(Path.Join(rootName, sibling.Name, "Katze.bin"), false);
        var otherFile = new TreeTarget(Path.Join(rootName, otherCase.Name, "Katze.bin"), false);
        var rootFile = new TreeTarget(Path.Join(rootName, "Katze.bin"), false);
        var emptyFile = new TreeTarget(Path.Join(parentTarget.Path, "leer"), false);
        TreeTarget[] targets =
        [
            subFile, directFile, siblingFile, otherFile, subTarget, parentTarget, rootFile, emptyFile,
            directFile, directFile with { IsFolder = true }, parentTarget with { IsFolder = false },
            new(Path.Join(rootName, "ÄSTE", "Katze.bin"), false),
            new(Path.Join(parentTarget.Path, "katze.bin"), false),
            new(Path.Join(parentTarget.Path, "fehlt"), false),
            new(Path.Join(rootName, "Äste-alt", "Unterordner"), true),
            new(parentTarget.Path + @"\\Katze.bin", false),
            new(rootName.ToLowerInvariant(), true)
        ];

        Check(VerifyBookmarkReference(root, []).Bytes == 0, "Eine leere Merkliste ergibt null Byte.");
        foreach (var order in new[] { targets, targets.Reverse().ToArray() })
        {
            var report = VerifyBookmarkReference(root, order);
            Check(report is { Bytes: 113, Rows.Length: 16 } &&
                report.Rows.Single(row => row.Target == subTarget) is { Bytes: 19, Incomplete: true, IncludedInParent: true } &&
                report.Rows.Single(row => row.Target == emptyFile) is { Bytes: 0, Incomplete: false, IncludedInParent: true },
                "Nur gefundene Kinder liegen in einer Eltersumme. Nullbyte-Dateien und Auslassungen bleiben erkennbar.");

            var withoutParent = VerifyBookmarkReference(root, order.Where(target => target != parentTarget).ToArray());
            Check(withoutParent.Rows.Single(row => row.Target == directFile) is { Bytes: 13, IncludedInParent: false } &&
                withoutParent.Rows.Single(row => row.Target == subTarget) is { Bytes: 19, IncludedInParent: false },
                "Nach Entfernen des Elternordners zählen die gemerkten Kinder.");
            var withRoot = VerifyBookmarkReference(root, [.. order, rootTarget]);
            Check(withRoot.Bytes == root.Bytes && withRoot.Rows[^1] is { IncludedInParent: false, Incomplete: true },
                "Ein gemerkter Stamm zählt seine Größe einmal.");
        }

        // Der Typwechsel ersetzt den gemerkten Ordner, die umbenannte Datei verschwindet aus ihren alten Zeilen.
        var changed = MakeFolder(rootName, [otherCase],
            [new("Neuer Name.bin", 71), new(parent.Name, 41)]);
        var changedReport = VerifyBookmarkReference(changed, targets);
        Check(changedReport is { Bytes: 68 } &&
            changedReport.Rows.Single(row => row.Target == parentTarget) is { Bytes: null, IncludedInParent: false, Incomplete: false } &&
            changedReport.Rows.Single(row => row.Target == rootFile) is { Bytes: null } &&
            changedReport.Rows.Single(row => row.Target == parentTarget with { IsFolder = false }) is { Bytes: 41 },
            "Ein neuer Snapshot meldet Verlust, Umbenennung und Typwechsel mit seinem aktuellen Stand.");

        Parallel.Invoke(() => VerifyBookmarkReference(root, targets), () => VerifyBookmarkReference(changed, targets));
    }
}

static void VerifyBookmarkLimits()
{
    var files = Enumerable.Range(1, BookmarkReport.Limit + 1).Select(i => new DiskFile($"Datei-{i}", i)).ToArray();
    var root = MakeFolder(RootPath, [], files);
    var targets = files.Select(file => new TreeTarget(Path.Join(RootPath, file.Name), false)).ToArray();
    var rootTarget = new TreeTarget(RootPath, true);
    for (int count = 199; count <= 201; count++)
    {
        var report = VerifyBookmarkReference(root, [targets[0], .. targets.Take(count), targets[0]]);
        int included = Math.Min(200, count);
        Check(report.Rows.Length == included && report.Bytes == included * (included + 1) / 2,
            "Bei 199, 200 und 201 Zielen zählen die ersten höchstens 200 unterschiedlichen Ziele.");
    }
    var full = VerifyBookmarkReference(root, [.. targets.Take(200), rootTarget]);
    Check(full is { Bytes: 20_100, Rows.Length: 200 } && full.Rows.All(row => !row.IncludedInParent),
        "Ein Ordner nach der Höchstgrenze verändert keine Summen.");
    var freed = VerifyBookmarkReference(root, [.. targets.Skip(1).Take(199), rootTarget]);
    Check(freed is { Bytes: 20_301, Rows.Length: 200 } && freed.Rows.Take(199).All(row => row.IncludedInParent),
        "Auf dem freigewordenen Platz zählt der neu gemerkte Elternordner.");
}

static void VerifyDeepBookmarks()
{
    const int depth = 1200;
    var leaf = MakeFolder("Ebene", [], [new("Katze.dat", 27)], skipped: 1);
    for (var index = 1; index < depth; index++)
        leaf = MakeFolder("Ebene", [leaf], [], skipped: 1);
    var root = MakeFolder(RootPath, [leaf], [], skipped: 1);
    var path = Path.Join(RootPath, string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat(leaf.Name, depth)));
    var folder = new TreeTarget(path, true);
    var file = new TreeTarget(Path.Join(path, "Katze.dat"), false);
    var above = new TreeTarget(Path.Join(RootPath, leaf.Name), true);
    Check(VerifyBookmarkReference(root, [file, folder, above]) is
        { Bytes: 27, Rows: [{ IncludedInParent: true }, { IncludedInParent: true, Incomplete: true }, { IncludedInParent: false }] },
        "Auch ein sehr tiefer Fund liegt unter dem exakten gemerkten Vorfahren.");
}

static BookmarkReport VerifyBookmarkReference(Folder root, TreeTarget[] targets)
{
    var index = new Dictionary<TreeTarget, (long Bytes, bool Incomplete, TreeTarget[] Parents)>();
    var pending = new Stack<(Folder Folder, string Path, TreeTarget[] Parents)>();
    pending.Push((root, root.Name, []));
    while (pending.TryPop(out var branch))
    {
        var target = new TreeTarget(branch.Path, true);
        index.Add(target, (branch.Folder.Bytes, branch.Folder.Skipped > 0, branch.Parents));
        TreeTarget[] parents = [.. branch.Parents, target];
        foreach (var file in branch.Folder.Files)
            index.Add(new(Path.Join(branch.Path, file.Name), false), (file.Bytes, false, parents));
        foreach (var child in branch.Folder.Folders)
            pending.Push((child, Path.Join(branch.Path, child.Name), parents));
    }
    var selected = targets.Distinct().Take(200).ToArray();
    var expected = selected.Select(target => index.TryGetValue(target, out var item)
        ? new BookmarkRow(target, item.Bytes, item.Parents.Any(selected.Contains), item.Incomplete)
        : new BookmarkRow(target, null, false, false)).ToArray();
    var report = BookmarkReport.Build(root, targets, default);
    Check(report.Rows.SequenceEqual(expected) &&
        report.Bytes == expected.Where(row => !row.IncludedInParent).Sum(row => row.Bytes ?? 0),
        "Reihenfolge, Größe, Status und Summe entsprechen der Referenz aus dem Snapshot-Baum.");
    return report;
}

static void VerifyLargeBookmarks()
{
    const int count = 1_000_000;
    const long factor = 10_000;
    var files = new DiskFile[count];
    for (int i = 0; i < files.Length; i++)
        files[i] = new($"Datei-{i}", i * factor);
    var root = MakeFolder(RootPath, [MakeFolder("Breit", [], files)], []);
    string branch = Path.Join(RootPath, "Breit");
    var missing = new TreeTarget(Path.Join(branch, "fehlt.dat"), false);
    var targets = Enumerable.Range(count - 199, 199)
        .Select(i => new TreeTarget(Path.Join(branch, $"Datei-{i}"), false)).Append(missing).ToArray();
    TreeTarget[] single = [missing];
    var singleScan = Measure(single);
    var batch = Measure(targets);
    Check(batch.Report.Rows.Length == 200 &&
        batch.Report.Rows.Take(199).Select(row => row.Bytes ?? -1)
            .SequenceEqual(Enumerable.Range(count - 199, 199).Select(i => i * factor)) &&
        batch.Report.Rows[^1] is { Bytes: null } &&
        batch.Report.Bytes == (count - 199L + count - 1) * 199 / 2 * factor,
        "Eine Million Geschwister und 200 Ziele ergeben die erwarteten Einzelwerte und eine 64-Bit-Summe.");
    Check(batch.Bytes < 150_000, "Der temporäre Speicherbedarf richtet sich nach der Merkliste.");
    Console.WriteLine($"   Merkliste mit 1.000.000 Geschwistern, 1 Ziel {singleScan.Milliseconds:F1} ms, " +
        $"200 Ziele {batch.Milliseconds:F1} ms und {batch.Bytes:N0} Byte temporär");

    (BookmarkReport Report, double Milliseconds, long Bytes) Measure(TreeTarget[] requests)
    {
        var report = BookmarkReport.Build(root, requests, default);
        var best = (Report: report, Milliseconds: double.MaxValue, Bytes: 0L);
        for (int i = 0; i < 3; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            long before = GC.GetAllocatedBytesForCurrentThread();
            report = BookmarkReport.Build(root, requests, default);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (milliseconds < best.Milliseconds)
                best = (report, milliseconds, allocated);
        }
        return best;
    }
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
    ExpectCanceled(() => Views.LocateFolder(empty, RootPath, Order.Name, false, canceled.Token), canceled.Token);
    var busy = MakeFolder(RootPath, [MakeFolder("Ziel", [], [])], files);
    ExpectCanceled(() => SpaceMap.Build(empty, RootPath, canceled.Token), canceled.Token);
    AbortQuery(token => SpaceMap.Build(busy, RootPath, token));
    ExpectCanceled(() => FileTypes.Build(empty, new(RootPath), canceled.Token), canceled.Token);
    ExpectCanceled(() => BookmarkReport.Build(empty, [], canceled.Token), canceled.Token);
    AbortQuery(token => BookmarkReport.Build(busy, [new(Path.Join(RootPath, "fehlt"), false)], token));
    ExpectCanceled(() => Views.LocateEntry(empty, "", false, Order.Name, true, canceled.Token), canceled.Token);
    foreach (var file in new[] { "fehlt", "finde" })
        AbortQuery(token => Views.LocateEntry(busy, Path.Join(RootPath, file), false, Order.Name, false, token, 2, "Alle"));
    AbortQuery(token => FileTypes.Build(busy, new(RootPath), token));
    AbortQuery(token => Read(busy, token: token, filter: new(RootPath, ExactExtension: "")));
    AbortQuery(token => Views.Build(busy, ["\0" + RootPath], "", Order.Size, true, token, groupBelow: 2, groupName: "Alle"));
    AbortQuery(token => Views.LocateFolder(busy, Path.Join(RootPath, "Ziel"), Order.Name, false, token, 2, "Alle"));
    AbortQuery(token => Views.LocateFolder(busy, Path.Join(RootPath, "Ziel"), Order.Name, false, token));
    foreach (var (search, filter) in new (string, FileFilter?)[] { ("", null), ("finde", null), ("", new(RootPath)) })
        AbortQuery(token => Read(busy, Order.Skipped, search: search, token: token, filter: filter));

    static void AbortQuery(Action<CancellationToken> run)
    {
        using var source = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        var work = Task.Factory.StartNew(() =>
        {
            started.Set();
            // Der Abbruch kann erst nach dem Ende einer kurzen Abfrage ankommen.
            do { run(source.Token); } while (!source.IsCancellationRequested);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            Check(started.Wait(TimeSpan.FromSeconds(5)), "Hintergrundabfrage startet.");
            var other = Read(MakeFolder(RootPath, [], [new("andere Datei", 7)]));
            Names(other, "andere Datei");
        }
        finally { source.Cancel(); }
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
