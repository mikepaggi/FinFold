using System;
using MediaBrowser.Model.Entities;
using FinFold.Playlists;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Entities.Audio;
int fail = 0;
void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fail++; }

var m720 = new Movie { Name = "Heat", ProductionYear = 1995 };
var m1080 = new Movie { Name = "Heat", ProductionYear = 1995 };
var mOther = new Movie { Name = "Heat", ProductionYear = 1986 };
Check("movie name+year match", ItemFingerprint.From(m720).Compare(ItemFingerprint.From(m1080), true) == MatchStrength.Name);
Check("movie different year no match", ItemFingerprint.From(m720).Compare(ItemFingerprint.From(mOther), true) == MatchStrength.None);
Check("name-only disabled", ItemFingerprint.From(m720).Compare(ItemFingerprint.From(m1080), false) == MatchStrength.None);
m720.SetProviderId("Imdb", "tt0113277"); m1080.SetProviderId("Imdb", "TT0113277");
Check("imdb match case-insensitive", ItemFingerprint.From(m720).Compare(ItemFingerprint.From(m1080), true) == MatchStrength.Provider);
mOther.SetProviderId("Imdb", "tt0090000");
var mSameName = new Movie { Name = "Heat", ProductionYear = 1995 }; mSameName.SetProviderId("Imdb", "tt9999999");
Check("conflicting ids beat same name", ItemFingerprint.From(m720).Compare(ItemFingerprint.From(mSameName), true) == MatchStrength.None);

var e1 = new Episode { Name = "Pilot", SeriesName = "The Show", ParentIndexNumber = 1, IndexNumber = 1 };
var e1b = new Episode { Name = "S01E01 - Pilot (1080p)", SeriesName = "The Show", ParentIndexNumber = 1, IndexNumber = 1 };
var e2 = new Episode { Name = "Pilot", SeriesName = "The Show", ParentIndexNumber = 1, IndexNumber = 2 };
Check("episode by S/E despite title", ItemFingerprint.From(e1).Compare(ItemFingerprint.From(e1b), true) == MatchStrength.Name);
Check("different episode", ItemFingerprint.From(e1).Compare(ItemFingerprint.From(e2), true) == MatchStrength.None);
Check("episode vs movie", ItemFingerprint.From(e1).Compare(ItemFingerprint.From(m720), true) == MatchStrength.None);

var a1 = new Audio { Name = "Café", Album = "Live", Artists = ["Band"] };
var a2 = new Audio { Name = "cafe", Album = "Live", Artists = ["Band"] };
var a3 = new Audio { Name = "Café", Album = "Studio", Artists = ["Band"] };
Check("audio accent/case insensitive", ItemFingerprint.From(a1).Compare(ItemFingerprint.From(a2), true) == MatchStrength.Name);
Check("audio different album", ItemFingerprint.From(a1).Compare(ItemFingerprint.From(a3), true) == MatchStrength.None);
var json = System.Text.Json.JsonSerializer.Serialize(new OrphanedEntry { Fingerprint = ItemFingerprint.From(m720) });
var back = System.Text.Json.JsonSerializer.Deserialize<OrphanedEntry>(json)!;
Check("orphan round-trips json", back.Fingerprint.Compare(ItemFingerprint.From(m1080), true) == MatchStrength.Provider);
return fail;
