using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace RoboGui
{
    /// <summary>
    /// User interface language. English texts are the keys; de.txt holds the German translation.
    /// German is used if the Windows display language is German, English in all other cases.
    /// </summary>
    public static class L
    {
        const string Switch = "--lang=";
        /// <summary>Command line override such as "--lang=en", or an empty string.</summary>
        public static readonly string Override;
        public static readonly bool German;
        public static readonly CultureInfo Culture;
        static readonly Dictionary<string, string> map = new Dictionary<string, string>();

        static L()
        {
            Override = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.StartsWith(Switch, StringComparison.OrdinalIgnoreCase)) ?? "";
            var lang = Override.Length > 0 ? Override.Substring(Switch.Length) : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            German = lang.Equals("de", StringComparison.OrdinalIgnoreCase);
            Culture = CultureInfo.GetCultureInfo(German ? "de-DE" : "en-US");
            if (!German) return;
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("de.txt"), Encoding.UTF8))
                for (string s; (s = r.ReadLine()) != null;)
                {
                    int i = s.IndexOf(" => ", StringComparison.Ordinal);
                    if (i > 0 && s[0] != '#') map[s.Substring(0, i).Replace("\\n", "\n")] = s.Substring(i + 4).Replace("\\n", "\n");
                }
        }

        /// <summary>Translates a text.</summary>
        public static string T(string en) { string s; return map.TryGetValue(en, out s) ? s : en; }
        /// <summary>Translates a format string and fills it in.</summary>
        public static string F(string en, params object[] a) { return string.Format(Culture, T(en), a); }
        /// <summary>Singular or plural; {0} is the number.</summary>
        public static string P(long n, string one, string many) { return F(n == 1 ? one : many, Fmt.Num(n)); }

        /// <summary>Translates the visible texts of the XAML source before it is loaded.</summary>
        public static string Xaml(string xaml)
        {
            if (!German) return xaml;
            return Regex.Replace(xaml, "\\b(Text|Content|ToolTip|Tag|Header)=\"(\\s*)([^\"{&]*?)(\\s*)\"", m =>
                m.Groups[1].Value + "=\"" + m.Groups[2].Value + SecurityElement.Escape(T(m.Groups[3].Value)) + m.Groups[4].Value + "\"");
        }
    }
}
