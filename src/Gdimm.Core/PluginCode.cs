using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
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
    sealed class Context(PluginInfo info) : AssemblyLoadContext(isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            // what the manager has itself (the plugin API, .NET) comes from the manager; the rest from the plugin's folder
            if (name.Name == "Gdimm.Plugin.Api" || info.Files.Keys.FirstOrDefault(f => f.Equals(name.Name + ".dll", StringComparison.OrdinalIgnoreCase)) is not { } file) return null;
            return Read(file);
        }

        public Assembly LoadMain() => Read(info.AssemblyFile);

        /// <summary>Only what the plugin had when it was looked at: ReadFile compares the bytes that are run with that.</summary>
        Assembly Read(string file) => LoadFromStream(new MemoryStream(info.ReadFile(file)));
    }

    static readonly string[] Since080 = ["Mods", "HasUnappliedChanges", "Fingerprint", "MultiplayerFingerprint", "PathOf", "FolderOf", "SteamAppId", "Log"];
    /// <summary>The same for GameMod, which had the others from the start.</summary>
    static readonly string[] Since085 = ["Held", "HeldBecause"];
    static readonly string[] Since089 = ["HasModsIn"];
    /// <summary>What came with 0.9.0: to IPluginHost, and to GameMod.</summary>
    static readonly string[] Since090 = ["OpenFolder", "ShowMods"], ModSince090 = ["Files"];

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
                    var assembly = new Context(info).LoadMain();
                    var type = assembly.GetType(info.TypeName) ?? throw new GdimmException($"there is no class {info.TypeName} in {info.AssemblyFile}");
                    known = (Activator.CreateInstance(type) as IPlugin ?? throw new GdimmException($"{info.TypeName} is not a plugin (it doesn't implement IPlugin)"), null);
                }
                catch (Exception e)
                {
                    if (e is not GdimmException) ErrorLog.Plugin(info, "being started", e);
                    known = (null, (e as TargetInvocationException)?.InnerException?.Message ?? e.Message);
                }
                Loaded[info.Id] = known;
            }
            return known.Instance ?? throw new GdimmException(known.Error!);
        }
    }

    /// <summary>
    /// For whoever makes a plugin: does its library have the class that plugin.json names, and does min_manager ask for a
    /// manager that has what the plugin uses. The library is only read here, not run.
    /// </summary>
    public static void CheckLibrary(PluginInfo info)
    {
        GdimmException Wrong(string what) => new($"{info.Label}: {what}");
        try
        {
            using var pe = new PEReader(new MemoryStream(info.ReadFile(info.AssemblyFile)));
            if (!pe.HasMetadata) throw new BadImageFormatException();
            var library = pe.GetMetadataReader();
            bool Is(EntityHandle handle, string type) => handle.Kind == HandleKind.TypeReference && library.GetTypeReference((TypeReferenceHandle)handle) is var r
                && library.StringComparer.Equals(r.Namespace, "Gdimm.Plugins") && library.StringComparer.Equals(r.Name, type);

            if (!info.TypeName.Contains('+'))      // a class inside another one is left for loading to find
            {
                var types = library.TypeDefinitions.Select(library.GetTypeDefinition).Where(t => !t.IsNested).ToList();
                string NameOf(TypeDefinition t) => t.Namespace.IsNil ? library.GetString(t.Name) : library.GetString(t.Namespace) + "." + library.GetString(t.Name);
                bool IsPlugin(TypeDefinition t) => t.GetInterfaceImplementations().Any(i => Is(library.GetInterfaceImplementation(i).Interface, "IPlugin"));
                var at = types.FindIndex(t => NameOf(t) == info.TypeName);
                if (at < 0)
                {
                    var plugins = types.Where(IsPlugin).Select(NameOf).ToList();
                    throw Wrong($"\"type\" names the class {info.TypeName}, which is not in {info.AssemblyFile}{(plugins.Count > 0 ? $". The plugin in it is {string.Join(" or ", plugins)}" : "")}");
                }
                var type = types[at];
                // a class made from another one may get IPlugin and more from there
                var fromScratch = type.BaseType.Kind == HandleKind.TypeReference && library.GetTypeReference((TypeReferenceHandle)type.BaseType) is var b && library.StringComparer.Equals(b.Name, "Object");
                if (fromScratch && !IsPlugin(type)) throw Wrong($"\"type\" names {info.TypeName}, which is not a plugin (it doesn't implement IPlugin)");
                var canBeMade = !type.Attributes.HasFlag(TypeAttributes.Abstract) && type.GetMethods().Select(library.GetMethodDefinition).Any(m =>
                {
                    if (!library.StringComparer.Equals(m.Name, ".ctor") || (m.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public) return false;
                    var signature = library.GetBlobReader(m.Signature);
                    signature.ReadSignatureHeader();
                    return signature.ReadCompressedInteger() == 0;
                });
                if (!canBeMade) throw Wrong($"the manager can't make a {info.TypeName}: it must be an ordinary class with a public constructor that takes nothing");
            }

            var starts = library.MemberReferences.Select(library.GetMemberReference).Any(m => library.StringComparer.Equals(m.Name, "Start") && Is(m.Parent, "IPluginHost"));
            var builds = library.TypeReferences.Any(t => Is(t, "IFileBuilder"));
            // what came with 0.8.0: the members of IPluginHost below, and nothing else there has these names
            var asked = library.MemberReferences.Select(library.GetMemberReference).Where(m => Is(m.Parent, "IPluginHost")).Select(m => library.GetString(m.Name).Replace("get_", "")).ToList();
            var ofMods = library.MemberReferences.Select(library.GetMemberReference).Where(m => Is(m.Parent, "GameMod")).Select(m => library.GetString(m.Name).Replace("get_", "").Replace("set_", "")).ToList();
            var later = asked.FirstOrDefault(Since080.Contains);
            var held = ofMods.FirstOrDefault(Since085.Contains);
            var newest = asked.FirstOrDefault(Since090.Contains) is { } call ? "host." + call : ofMods.FirstOrDefault(ModSince090.Contains) is { } part ? "GameMod." + part : null;
            if ((newest is not null ? (newest, "0.9.0") : asked.FirstOrDefault(Since089.Contains) is { } other ? ("host." + other, "0.8.9") : held is not null ? ("GameMod." + held, "0.8.5") : later is not null ? ("host." + later, "0.8.0") : starts ? ("host.Start", "0.6.8") : builds ? ("IFileBuilder", "0.6.7") : default((string, string)?)) is var (uses, since) && (info.MinManager is null || info.MinManager < ModVersion.Parse(since)))
                throw Wrong($"it uses {uses}, which GDIMM has since {since}. Say so in plugin.json: \"min_manager\": \"{since}\"");
        }
        catch (BadImageFormatException)
        {
            throw Wrong($"\"assembly\" names {info.AssemblyFile}, which is not a .NET library");
        }
    }

    /// <summary>For whoever makes a plugin: runs it, and looks whether a mod's step could name what it says it makes and builds. Null when all is well.</summary>
    public static string? CheckNames(PluginInfo info)
    {
        IPlugin plugin;
        try
        {
            plugin = Load(info);
        }
        catch (GdimmException e)
        {
            return $"The plugin {info.Name} can't be used: {e.Message}.";
        }
        foreach (var name in ((plugin as IFileMaker)?.Makes ?? []).Concat((plugin as IFileBuilder)?.Builds ?? []))
            if (!Regex.IsMatch(name, "^[a-z0-9_-]{1,32}$")) return $"The plugin {info.Name} offers '{name}', which no mod can ask for: a name in Makes or Builds is 1-32 of a-z 0-9 _ -.";
        return null;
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
        return (new WritesDown(info, builder), info.ContentId);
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
        return (original, source) =>
        {
            try
            {
                return maker.Make(name, original, source);
            }
            catch (Exception e)
            {
                // a plugin says what the player has to do by throwing a sentence (PLUGINS.md): that isn't a fault of it
                if (e is not (InvalidOperationException or GdimmException)) ErrorLog.Plugin(info, $"making '{name}'", e);
                throw;
            }
        };
    }

    /// <summary>A plugin's builder: what it throws goes into errors.log whole, before the player is told the message.</summary>
    sealed class WritesDown(PluginInfo info, IFileBuilder builder) : IFileBuilder
    {
        public IReadOnlyList<string> Builds => builder.Builds;

        public BuildPlan Plan(string name, BuildJob job)
        {
            try
            {
                return builder.Plan(name, job);
            }
            catch (Exception e)
            {
                // a plugin says what the player has to do by throwing a sentence (PLUGINS.md): that isn't a fault of it
                if (e is not (InvalidOperationException or GdimmException)) ErrorLog.Plugin(info, $"planning '{name}'", e);
                throw;
            }
        }

        public void Build(string name, BuildJob job, IBuildOutput output)
        {
            try
            {
                builder.Build(name, job, output);
            }
            catch (Exception e)
            {
                ErrorLog.Plugin(info, $"building '{name}'", e);
                throw;
            }
        }
    }
}
