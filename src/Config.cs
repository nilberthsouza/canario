using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Canario
{
    public static class Log
    {
        public static void Write(string line)
        {
            try
            {
                Directory.CreateDirectory(Config.Folder);
                string file = Path.Combine(Config.Folder, "log.txt");
                if (File.Exists(file) && new FileInfo(file).Length > 200000) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("s") + " " + line + Environment.NewLine);
            }
            catch (IOException) { }
        }
    }

    public class Config
    {
        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Canario");

        public bool StartWithWindows = true;
        public bool BlockCallMode = true;
        public byte Profile = 5;  // last noise cancelling profile used
        public byte Level = 2;
        public byte[] Original;   // equalizer found on the headset the first time
        public double[] Mine;     // the user's saved curve

        static string FilePath { get { return Path.Combine(Folder, "config.txt"); } }

        public static Config Load()
        {
            Config c = new Config();
            try
            {
                if (!File.Exists(FilePath)) return c;
                Dictionary<string, string> v = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int at = line.IndexOf('=');
                    if (at > 0) v[line.Substring(0, at)] = line.Substring(at + 1);
                }
                string s;
                if (v.TryGetValue("startup", out s)) c.StartWithWindows = s == "1";
                if (v.TryGetValue("block", out s)) c.BlockCallMode = s == "1";
                if (v.TryGetValue("profile", out s)) c.Profile = byte.Parse(s);
                if (v.TryGetValue("level", out s)) c.Level = byte.Parse(s);
                if (v.TryGetValue("original", out s)) c.Original = Convert.FromBase64String(s);
                if (v.TryGetValue("mine", out s))
                    c.Mine = Array.ConvertAll(s.Split(';'), delegate(string x) { return double.Parse(x, CultureInfo.InvariantCulture); });
            }
            catch (Exception ex) { Log.Write("config: " + ex.Message); }
            return c;
        }

        public void Save()
        {
            List<string> lines = new List<string>
            {
                "startup=" + (StartWithWindows ? "1" : "0"),
                "block=" + (BlockCallMode ? "1" : "0"),
                "profile=" + Profile,
                "level=" + Level
            };
            if (Original != null) lines.Add("original=" + Convert.ToBase64String(Original));
            if (Mine != null)
                lines.Add("mine=" + string.Join(";", Array.ConvertAll(Mine, delegate(double x) { return x.ToString(CultureInfo.InvariantCulture); })));
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch (IOException ex) { Log.Write("config: " + ex.Message); }
        }
    }
}
