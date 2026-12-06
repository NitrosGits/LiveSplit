// RunMetadata without the speedrun.com lookups of the Windows version.
using System;
using System.Collections.Generic;
using System.Linq;

namespace LiveSplit.Model;

public class RunMetadata(IRun run)
{
    public IRun LiveSplitRun { get; } = run;

    public event EventHandler PropertyChanged;

    public string RunID { get; set => Set(ref field, value, true); }
    public string PlatformName { get; set => Set(ref field, value, true); }
    public string RegionName { get; set => Set(ref field, value, true); }
    public bool UsesEmulator { get; set; }
    public IDictionary<string, string> VariableValueNames { get; set; } = new Dictionary<string, string>();

    /// <summary>
    ///     A dictionary mapping custom variable names to <see cref="CustomVariable"/> objects.
    /// </summary>
    public Dictionary<string, CustomVariable> CustomVariables { get; private set; } = [];

    /// <summary>
    ///     Gets the custom variable with the specified <paramref name="name"/> if it exists;
    ///     otherwise, adds a new one.
    /// </summary>
    /// <param name="name">
    ///     The key of the custom variable to get or add.
    /// </param>
    /// <returns>
    ///     The custom variable corresponding to the specified <paramref name="name"/>.
    /// </returns>
    public CustomVariable GetOrAddCustomVariable(string name)
    {
        if (!CustomVariables.TryGetValue(name, out CustomVariable variable))
        {
            CustomVariables.Add(name, variable = new());
        }

        return variable;
    }

    /// <summary>
    ///     Gets the value of the custom variable corresponding to <paramref name="name"/>.
    /// </summary>
    /// <param name="name">
    ///     The key of the custom variable whose value to get.
    /// </param>
    /// <returns>
    ///     The value of the custom variable corresponding to <paramref name="name"/>.
    /// </returns>
    public string CustomVariableValue(string name)
    {
        return GetOrAddCustomVariable(name).Value;
    }

    /// <summary>
    ///     Sets a custom variable, mapping <paramref name="name"/> to <paramref name="value"/>.
    /// </summary>
    /// <param name="name">
    ///     The key of the custom variable.
    /// </param>
    /// <param name="value">
    ///     The value which the custom variable should have.
    /// </param>
    public void SetCustomVariable(string name, string value)
    {
        CustomVariable v = GetOrAddCustomVariable(name);
        v.Value = value;
        if (v.IsPermanent)
        {
            LiveSplitRun.HasChanged = true;
        }
    }

    public void Refresh() { }

    public RunMetadata Clone(IRun run)
    {
        return new RunMetadata(run)
        {
            RunID = RunID,
            PlatformName = PlatformName,
            RegionName = RegionName,
            UsesEmulator = UsesEmulator,
            VariableValueNames = VariableValueNames.ToDictionary(x => x.Key, x => x.Value),
            CustomVariables = CustomVariables.ToDictionary(x => x.Key, x => x.Value.Clone()),
        };
    }

    private void Set(ref string field, string value, bool clearRunID)
    {
        if (field != value)
        {
            field = value;
            PropertyChanged?.Invoke(this, new MetadataChangedEventArgs(clearRunID));
        }
    }
}

/// <summary>
///     A custom variable that has a value and can be marked permanent.
/// </summary>
public sealed class CustomVariable
{
    /// <summary>
    ///     The current value of the custom variable.
    /// </summary>
    public string Value { get; set; }

    /// <summary>
    ///     Gets a value indicating whether the custom variable should be saved in the run permanently.
    /// </summary>
    /// <value>
    ///     <see langword="false"/> initially. Once set to <see langword="true"/>, will remain as such.
    /// </value>
    public bool IsPermanent { get; private set; }

    /// <summary>
    ///     Creates a new instance of the <see cref="CustomVariable"/> class
    ///     with a default value, not permanent.
    /// </summary>
    public CustomVariable()
        : this(null, false) { }

    /// <summary>
    ///     Creates a new instance of the <see cref="CustomVariable"/> class
    ///     with the specified <paramref name="value"/> and permanence.
    /// </summary>
    /// <param name="value">
    ///     The value of the custom variable.
    /// </param>
    /// <param name="isPermanent">
    ///     Indicates whether it should be saved in the run permanently.
    /// </param>
    public CustomVariable(string value, bool isPermanent)
    {
        Value = value;
        IsPermanent = isPermanent;
    }

    /// <summary>
    ///     Makes the custom variable permanent.
    /// </summary>
    /// <returns>
    ///     The same custom variable object marked permanent.
    /// </returns>
    public CustomVariable AsPermanent()
    {
        IsPermanent = true;
        return this;
    }

    /// <summary>
    ///     Constructs a new custom variable with the same value and permanence.
    /// </summary>
    /// <returns>
    ///     A copy of the custom variable.
    /// </returns>
    public CustomVariable Clone()
    {
        return new CustomVariable(Value, IsPermanent);
    }
}
