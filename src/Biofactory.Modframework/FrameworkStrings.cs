using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace Biofactory.Modframework;

internal sealed class FrameworkStrings : ITableProvider, IDisposable
{
    private readonly Dictionary<string, LocalText> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<LocaleIdentifier, StringTable> tables = new();
    private readonly SharedTableData shared = ScriptableObject.CreateInstance<SharedTableData>();
    private readonly LocalizedStringDatabase database;
    private readonly ITableProvider? previous;
    private readonly string name;

    internal FrameworkStrings()
    {
        var id = Guid.NewGuid();
        name = $"Biofactory.Modframework.{id:N}";
        shared.TableCollectionName = name;
        AccessTools.PropertySetter(typeof(SharedTableData), nameof(SharedTableData.TableCollectionNameGuid))
            .Invoke(shared, new object[] { id });
        database = LocalizationSettings.StringDatabase;
        previous = database.TableProvider;
        database.TableProvider = this;
    }

    internal LocalizedString Text(string key, LocalText text)
    {
        entries.Add(key, text);
        foreach (var table in tables)
            table.Value.AddEntry(key, text.Resolve(table.Key.Code));
        return new LocalizedString(name, key);
    }

    public AsyncOperationHandle<TTable> ProvideTableAsync<TTable>(string tableCollectionName, Locale locale)
        where TTable : LocalizationTable
    {
        if (tableCollectionName != name || typeof(TTable) != typeof(StringTable))
            return previous?.ProvideTableAsync<TTable>(tableCollectionName, locale) ?? default;

        if (!tables.TryGetValue(locale.Identifier, out var table))
        {
            table = ScriptableObject.CreateInstance<StringTable>();
            table.SharedData = shared;
            table.LocaleIdentifier = locale.Identifier;
            foreach (var entry in entries)
                table.AddEntry(entry.Key, entry.Value.Resolve(locale.Identifier.Code));
            tables.Add(locale.Identifier, table);
        }
        return Addressables.ResourceManager.CreateCompletedOperation((TTable)(LocalizationTable)table, null);
    }

    public void Dispose()
    {
        if (ReferenceEquals(database.TableProvider, this))
            database.TableProvider = previous;
        database.ReleaseTable(name);
        foreach (var table in tables.Values)
            Object.Destroy(table);
        Object.Destroy(shared);
    }
}
