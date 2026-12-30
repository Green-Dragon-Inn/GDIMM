using System.Reflection;
using System.Runtime.Loader;
using Gdimm.Plugins;

namespace Gdimm.Core;

/// <summary>
/// Loads what a plugin brings: its library, and the class in it that is the plugin. The window needs it for the plugin's
/// pages, and both the window and the command line need it when a mod's "derive" step asks a plugin to make a file.
/// A plugin is loaded once and stays as it is, until Forget: then the next Load reads its files again, which is how a
/// newer build of a plugin starts to run without the program being started again. Each load has a room of its own
/// (an AssemblyLoadContext), so the new build's library stands beside the old one's; the old one is not unloaded, it
/// is only no longer asked for anything, and takes its few hundred KB with it when the program ends.
/// </summary>
public static class PluginCode
{
    sealed class Context(string dir) : AssemblyLoadContext(isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            // what the manager has itself (the plugin API, .NET) comes from the manager; the rest from the plugin's folder
            var path = Path.Combine(dir, name.Name + ".dll");
            if (name.Name == "Gdimm.Plugin.Api" || !File.Exists(path)) return null;
            return LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
        }

        public Assembly LoadMain(string path) => LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
    }

    static readonly Dictionary<string, (IPlugin? Instance, string? Error)> Loaded = new(StringComparer.Ordinal);

    /// <summary>The plugin, running. Throws with the reason when it can't be loaded; the reason is remembered, it is not tried again.</summary>
    public static IPlugin Load(PluginInfo info)
    {
        lock (Loaded)
        {
            if (!Loaded.TryGetValue(info.Id, out var known))
            {
                try
                {
                    if (info.MinManager is { } min && min > ModVersion.Parse(ManagerInfo.Version))
                        throw new GdimmException($"it needs GDIMM {min} or newer; this is {ManagerInfo.Version}");
                    var assembly = new Context(info.Location).LoadMain(info.AssemblyPath);
                    var type = assembly.GetType(info.TypeName) ?? throw new GdimmException($"there is no class {info.TypeName} in {info.AssemblyFile}");
                    known = (Activator.CreateInstance(type) as IPlugin ?? throw new GdimmException($"{info.TypeName} is not a plugin (it doesn't implement IPlugin)"), null);
                }
                catch (Exception e)
                {
                    known = (null, (e as TargetInvocationException)?.InnerException?.Message ?? e.Message);
                }
                Loaded[info.Id] = known;
            }
            return known.Instance ?? throw new GdimmException(known.Error!);
        }
    }

    /// <summary>Forgets a plugin that was loaded (or that couldn't be), so that the next Load reads what is installed now.</summary>
    public static void Forget(string id)
    {
        lock (Loaded) Loaded.Remove(id);
    }

    /// <summary>What a "build" step asks for: the plugin's way to put mods' files into the game, with the plugin's build so a newer plugin builds anew. Null when the plugin doesn't build that.</summary>
    public static (IFileBuilder Builder, string Build)? Builder(PluginInfo info, string name)
    {
        IPlugin plugin;
        try
        {
            plugin = Load(info);
        }
        catch (GdimmException e)
        {
            throw new GdimmException($"the plugin {info.Name} can't be used: {e.Message}");
        }
        if (plugin is not IFileBuilder builder || !builder.Builds.Contains(name)) return null;
        return (builder, info.ContentId);
    }

    /// <summary>What a "derive" step asks for: the plugin's way to make the file called name. Null when the plugin doesn't make that.</summary>
    public static FileMaker? Maker(PluginInfo info, string name)
    {
        IPlugin plugin;
        try
        {
            plugin = Load(info);
        }
        catch (GdimmException e)
        {
            throw new GdimmException($"the plugin {info.Name} can't be used: {e.Message}");
        }
        if (plugin is not IFileMaker maker || !maker.Makes.Contains(name)) return null;
        return (original, source) => maker.Make(name, original, source);
    }
}
