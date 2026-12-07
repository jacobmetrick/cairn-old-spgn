// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.Json;
using SpgnDump;

// spgn-dump: a schema-free reader for .spgn tapes, written from this spec.
//   spgn-dump dump <tape.spgn> [--max-bytes N]   decoded tape as JSON (stdout)
//   spgn-dump summary <tape.spgn>                structure only: kinds, key sets, key order, anchors (no values)
//   spgn-dump vectors <dir>                      (re)write the golden test vectors and their JSON

if (args.Length < 2) { Console.Error.WriteLine("usage: spgn-dump dump|summary <tape> | vectors <dir>"); return 2; }
switch (args[0])
{
    case "dump":
    {
        int max = args.Length > 3 && args[2] == "--max-bytes" ? int.Parse(args[3]) : 0;
        var tape = Tape.Parse(File.ReadAllBytes(args[1]));
        Console.Out.Write(ToJson(tape, max));
        foreach (var p in tape.Problems) Console.Error.WriteLine("problem: " + p);
        return tape.CrcValid && tape.Problems.Count == 0 ? 0 : 1;
    }
    case "summary": Summary.Print(Tape.Parse(File.ReadAllBytes(args[1]))); return 0;
    case "vectors": Vectors.WriteAll(args[1]); return 0;
    default: Console.Error.WriteLine("unknown command"); return 2;
}

static string ToJson(Tape tape, int max) => tape.ToJson(max);
