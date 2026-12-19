namespace TarazedCad.Text;

/// <summary>
/// The Hershey Roman Simplex single-stroke font (printable ASCII 32..126), for CNC engraving with a tool: every glyph is a
/// set of open polylines (pen strokes), not filled outlines.
/// <para>
/// Acknowledgements required by the distribution this data comes from (the data itself is in the public domain):
/// The Hershey Fonts were originally created by Dr. A. V. Hershey while working at the U. S. National Bureau of Standards.
/// The format of the Font data in this distribution was originally created by James Hurt, Cognition, Inc.,
/// 900 Technology Park Drive, Billerica, MA 01821. The glyphs below are the ASCII-ordered "Roman Simplex" set
/// (futural.jhf / romans), transcribed unchanged in that format.
/// </para>
/// <para>
/// Format of each entry: two characters giving the left and right side bearings, then coordinate pairs; every
/// coordinate is a character whose offset from 'R' is the value (x right, y down). The pair " R" lifts the pen.
/// The cap line is at y = -12 and the baseline at y = 9 (cap height 21 units); descenders reach y = 16.
/// </para>
/// </summary>
public static class HersheyFont
{
    /// <summary>Cap height in font units (baseline to the top of 'H').</summary>
    public const double CapHeight = 21;
    /// <summary>x-height in font units (baseline to the top of 'x').</summary>
    public const double XHeight = 14;
    /// <summary>Descender depth in font units (positive, below the baseline).</summary>
    public const double Descent = 7;
    /// <summary>Default line pitch in font units (Hershey's 32-unit body).</summary>
    public const double LineHeight = 32;

    /// <summary>One glyph: advance width and pen strokes in font units (x from the pen position, y up from the baseline).</summary>
    public sealed class Glyph
    {
        internal Glyph(double advance, IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes) { Advance = advance; Strokes = strokes; }
        /// <summary>Horizontal advance (right minus left bearing).</summary>
        public double Advance { get; }
        /// <summary>Open polylines, each with at least two points.</summary>
        public IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes { get; }
    }

    // Parsed glyphs, filled on first use; Volatile reads/writes make the lazy fill safe across threads (two threads may
    // both parse a glyph, which is harmless).
    private static readonly Glyph?[] Cache = new Glyph?[95];

    /// <summary>True when the character has a glyph (printable ASCII).</summary>
    public static bool Has(int codepoint) => codepoint >= 32 && codepoint <= 126;

    /// <summary>The glyph of a character; characters outside printable ASCII map to '?'.</summary>
    public static Glyph Get(int codepoint)
    {
        if (!Has(codepoint)) codepoint = '?';
        int i = codepoint - 32;
        var g = Volatile.Read(ref Cache[i]);
        if (g != null) return g;
        g = Parse(Data[i]);
        Volatile.Write(ref Cache[i], g);
        return g;
    }

    private static Glyph Parse(string s)
    {
        int left = s[0] - 'R', right = s[1] - 'R';
        var strokes = new List<IReadOnlyList<(double, double)>>();
        var cur = new List<(double, double)>();
        for (int k = 2; k + 1 < s.Length; k += 2)
        {
            if (s[k] == ' ' && s[k + 1] == 'R')
            {
                if (cur.Count >= 2) strokes.Add(cur);
                cur = new List<(double, double)>();
                continue;
            }
            // x measured from the left bearing (the pen position); y flipped from Hershey's y-down to y-up from the
            // baseline (which sits at Hershey y = 9).
            double x = s[k] - 'R' - left, y = 9 - (s[k + 1] - 'R');
            cur.Add((x, y));
        }
        if (cur.Count >= 2) strokes.Add(cur);
        return new Glyph(right - left, strokes);
    }

    /// <summary>Raw glyph records for ASCII 32..126 (see the class remarks for the encoding).</summary>
    private static readonly string[] Data =
    {
        "JZ", // space
        "MWRFRT RRYQZR[SZRY", // !
        "JZNFNM RVFVM", // quote
        "H]SBLb RYBRb RLOZO RKUYU", // #
        "H\\PBP_ RTBT_ RYIWGTFPFMGKIKKLMMNOOUQWRXSYUYXWZT[P[MZKX", // $
        "F^[FI[ RNFPHPJOLMMKMIKIIJGLFNFPGSHVHYG[F RWTUUTWTYV[X[ZZ[X[VYTWT", // %
        "E_\\O\\N[MZMYNXPVUTXRZP[L[JZIYHWHUISJRQNRMSKSIRGPFNGMIMKNNPQUXWZY[[[\\Z\\Y", // &
        "MWRHQGRFSGSIRKQL", // '
        "KYVBTDRGPKOPOTPYR]T`Vb", // (
        "KYNBPDRGTKUPUTTYR]P`Nb", // )
        "JZRLRX RMOWU RWOMU", // *
        "E_RIR[ RIR[R", // +
        "NVSWRXQWRVSWSYQ[", // ,
        "E_IR[R", // -
        "NVRVQWRXSWRV", // .
        "G][BIb", // /
        "H\\QFNGLJKOKRLWNZQ[S[VZXWYRYOXJVGSFQF", // 0
        "H\\NJPISFS[", // 1
        "H\\LKLJMHNGPFTFVGWHXJXLWNUQK[Y[", // 2
        "H\\MFXFRNUNWOXPYSYUXXVZS[P[MZLYKW", // 3
        "H\\UFKTZT RUFU[", // 4
        "H\\WFMFLOMNPMSMVNXPYSYUXXVZS[P[MZLYKW", // 5
        "H\\XIWGTFRFOGMJLOLTMXOZR[S[VZXXYUYTXQVOSNRNOOMQLT", // 6
        "H\\YFO[ RKFYF", // 7
        "H\\PFMGLILKMMONSOVPXRYTYWXYWZT[P[MZLYKWKTLRNPQOUNWMXKXIWGTFPF", // 8
        "H\\XMWPURRSQSNRLPKMKLLINGQFRFUGWIXMXRWWUZR[P[MZLX", // 9
        "NVROQPRQSPRO RRVQWRXSWRV", // :
        "NVROQPRQSPRO RSWRXQWRVSWSYQ[", // ;
        "F^ZIJRZ[", // <
        "E_IO[O RIU[U", // =
        "F^JIZRJ[", // >
        "I[LKLJMHNGPFTFVGWHXJXLWNVORQRT RRYQZR[SZRY", // ?
        "E`WNVLTKQKOLNMMPMSNUPVSVUUVS RQKOMNPNSOUPV RWKVSVUXVZV\\T]Q]O\\L[JYHWGTFQFNGLHJJILHOHRIUJWLYNZQ[T[WZYYZX RXKWSWUXV", // @
        "I[RFJ[ RRFZ[ RMTWT", // A
        "G\\KFK[ RKFTFWGXHYJYLXNWOTP RKPTPWQXRYTYWXYWZT[K[", // B
        "H]ZKYIWGUFQFOGMILKKNKSLVMXOZQ[U[WZYXZV", // C
        "G\\KFK[ RKFRFUGWIXKYNYSXVWXUZR[K[", // D
        "H[LFL[ RLFYF RLPTP RL[Y[", // E
        "HZLFL[ RLFYF RLPTP", // F
        "H]ZKYIWGUFQFOGMILKKNKSLVMXOZQ[U[WZYXZVZS RUSZS", // G
        "G]KFK[ RYFY[ RKPYP", // H
        "NVRFR[", // I
        "JZVFVVUYTZR[P[NZMYLVLT", // J
        "G\\KFK[ RYFKT RPOY[", // K
        "HYLFL[ RL[X[", // L
        "F^JFJ[ RJFR[ RZFR[ RZFZ[", // M
        "G]KFK[ RKFY[ RYFY[", // N
        "G]PFNGLIKKJNJSKVLXNZP[T[VZXXYVZSZNYKXIVGTFPF", // O
        "G\\KFK[ RKFTFWGXHYJYMXOWPTQKQ", // P
        "G]PFNGLIKKJNJSKVLXNZP[T[VZXXYVZSZNYKXIVGTFPF RSWY]", // Q
        "G\\KFK[ RKFTFWGXHYJYLXNWOTPKP RRPY[", // R
        "H\\YIWGTFPFMGKIKKLMMNOOUQWRXSYUYXWZT[P[MZKX", // S
        "JZRFR[ RKFYF", // T
        "G]KFKULXNZQ[S[VZXXYUYF", // U
        "I[JFR[ RZFR[", // V
        "F^HFM[ RRFM[ RRFW[ R\\FW[", // W
        "H\\KFY[ RYFK[", // X
        "I[JFRPR[ RZFRP", // Y
        "H\\YFK[ RKFYF RK[Y[", // Z
        "KYOBOb RPBPb ROBVB RObVb", // [
        "KYKFY^", // backslash
        "KYTBTb RUBUb RNBUB RNbUb", // ]
        "JZRDJR RRDZR", // ^
        "I[Ib[b", // _
        "NVSKQMQORPSORNQO", // `
        "I\\XMX[ RXPVNTMQMONMPLSLUMXOZQ[T[VZXX", // a
        "H[LFL[ RLPNNPMSMUNWPXSXUWXUZS[P[NZLX", // b
        "I[XPVNTMQMONMPLSLUMXOZQ[T[VZXX", // c
        "I\\XFX[ RXPVNTMQMONMPLSLUMXOZQ[T[VZXX", // d
        "I[LSXSXQWOVNTMQMONMPLSLUMXOZQ[T[VZXX", // e
        "MYWFUFSGRJR[ ROMVM", // f
        "I\\XMX]W`VaTbQbOa RXPVNTMQMONMPLSLUMXOZQ[T[VZXX", // g
        "I\\MFM[ RMQPNRMUMWNXQX[", // h
        "NVQFRGSFREQF RRMR[", // i
        "MWRFSGTFSERF RSMS^RaPbNb", // j
        "IZMFM[ RWMMW RQSX[", // k
        "NVRFR[", // l
        "CaGMG[ RGQJNLMOMQNRQR[ RRQUNWMZM\\N]Q][", // m
        "I\\MMM[ RMQPNRMUMWNXQX[", // n
        "I\\QMONMPLSLUMXOZQ[T[VZXXYUYSXPVNTMQM", // o
        "H[LMLb RLPNNPMSMUNWPXSXUWXUZS[P[NZLX", // p
        "I\\XMXb RXPVNTMQMONMPLSLUMXOZQ[T[VZXX", // q
        "KXOMO[ ROSPPRNTMWM", // r
        "J[XPWNTMQMNNMPNRPSUTWUXWXXWZT[Q[NZMX", // s
        "MYRFRWSZU[W[ ROMVM", // t
        "I\\MMMWNZP[S[UZXW RXMX[", // u
        "JZLMR[ RXMR[", // v
        "G]JMN[ RRMN[ RRMV[ RZMV[", // w
        "J[MMX[ RXMM[", // x
        "JZLMR[ RXMR[P_NaLbKb", // y
        "J[XMM[ RMMXM RM[X[", // z
        "KYTBRCQDPFPHQJRKSMSOQQ RRCQEQGRISJTLTNSPORSTTVTXSZR[Q]Q_Ra RQSSUSWRYQZP\\P^Q`RaTb", // {
        "NVRBRb", // |
        "KYPBRCSDTFTHSJRKQMQOSQ RRCSESGRIQJPLPNQPURQTPVPXQZR[S]S_Ra RSSQUQWRYSZT\\T^S`RaPb", // }
        "F^IUISJPLONOPPTSVTXTZS[Q RISJQLPNPPQTTVUXUZT[Q[O", // ~
    };
}
