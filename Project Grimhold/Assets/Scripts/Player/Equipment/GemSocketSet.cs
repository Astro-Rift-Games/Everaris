using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The gem sockets of one equipment piece (Doc 25 section 6): a count up to the piece maximum
/// (<see cref="GemSocketRules.MaxSockets"/>) and one <see cref="WeaponGemSocket"/> per socket. A value type with inline
/// fields, so copies never share state and equality is by value. It owns the storage, install and validation rules that
/// <see cref="WeaponInstanceModifiers"/> and <see cref="EquipmentInstance"/> reuse; gem compatibility is not decided here.
/// </summary>
[Serializable]
public struct GemSocketSet : IEquatable<GemSocketSet>
{
    /// <summary>Largest socket count of any piece (the Chest); the inline storage holds exactly this many sockets.</summary>
    public const int AbsoluteMaxCount = 5;

    [SerializeField] private GemSocketPieceKind _kind;
    [SerializeField] private int _count;
    [SerializeField] private WeaponGemSocket _socket0;
    [SerializeField] private WeaponGemSocket _socket1;
    [SerializeField] private WeaponGemSocket _socket2;
    [SerializeField] private WeaponGemSocket _socket3;
    [SerializeField] private WeaponGemSocket _socket4;

    public GemSocketPieceKind Kind => _kind;
    public int Count => _count;

    private GemSocketSet(GemSocketPieceKind kind, int count, WeaponGemSocket s0, WeaponGemSocket s1, WeaponGemSocket s2,
        WeaponGemSocket s3, WeaponGemSocket s4)
    {
        _kind = kind;
        _count = count;
        _socket0 = s0.Normalize();
        _socket1 = s1.Normalize();
        _socket2 = s2.Normalize();
        _socket3 = s3.Normalize();
        _socket4 = s4.Normalize();
    }

    /// <summary>
    /// Builds a set without checking it, so a persisted or generated value can be rejected with an explicit reason by
    /// <see cref="TryValidate"/> instead of being silently corrected. Callers must validate before trusting it.
    /// </summary>
    internal static GemSocketSet CreateUnchecked(GemSocketPieceKind kind, int count, WeaponGemSocket s0, WeaponGemSocket s1,
        WeaponGemSocket s2, WeaponGemSocket s3, WeaponGemSocket s4) => new(kind, count, s0, s1, s2, s3, s4);

    /// <summary>A set of <paramref name="count"/> empty sockets, at most the maximum of the piece.</summary>
    public static bool TryCreate(GemSocketPieceKind kind, int count, out GemSocketSet set, out string error)
    {
        set = CreateUnchecked(kind, count, default, default, default, default, default);
        if (set.TryValidate(out error)) return true;
        set = default;
        return false;
    }

    /// <summary>A set with one socket per entry (empty or occupied), at most the maximum of the piece.</summary>
    public static bool TryCreate(GemSocketPieceKind kind, IReadOnlyList<WeaponGemSocket> sockets, out GemSocketSet set, out string error)
    {
        int count = sockets?.Count ?? 0;
        if (count > AbsoluteMaxCount)
        {
            set = default;
            error = $"A piece cannot hold {count} gem sockets (the largest piece holds {AbsoluteMaxCount}).";
            return false;
        }

        set = CreateUnchecked(kind, count, At(sockets, 0), At(sockets, 1), At(sockets, 2), At(sockets, 3), At(sockets, 4));
        if (set.TryValidate(out error)) return true;
        set = default;
        return false;
    }

    /// <summary>Returns one of the existing sockets, empty or occupied.</summary>
    public bool TryGetSocket(int index, out WeaponGemSocket socket)
    {
        if (index < 0 || index >= _count || index >= AbsoluteMaxCount)
        {
            socket = default;
            return false;
        }

        socket = Read(index);
        return true;
    }

    /// <summary>
    /// Installs a socketable gem permanently in the lowest empty socket. A rejection leaves the set unchanged and
    /// returns it as <paramref name="installed"/>.
    /// </summary>
    public bool TryInstall(LootDefinition gem, GemInstance instance, out GemSocketSet installed, out WeaponGemInstallFailure failure)
    {
        installed = this;
        if (gem == null || !gem.IsSocketableGem || !gem.LootId.IsValid)
        {
            failure = WeaponGemInstallFailure.NotAGem;
            return false;
        }

        if (_count <= 0)
        {
            failure = WeaponGemInstallFailure.NoGemSockets;
            return false;
        }

        for (int index = 0; index < _count && index < AbsoluteMaxCount; index++)
        {
            if (Read(index).IsOccupied) continue;
            WeaponGemSocket.TryCreateOccupied(gem.LootId, instance, out WeaponGemSocket occupied, out _);
            installed.Write(index, occupied);
            failure = WeaponGemInstallFailure.None;
            return true;
        }

        failure = WeaponGemInstallFailure.NoEmptyGemSocket;
        return false;
    }

    /// <summary>The count must fit the piece and no gem may sit beyond the last socket.</summary>
    public bool TryValidate(out string error)
    {
        int max = GemSocketRules.MaxSockets(_kind);
        if (_count < 0 || _count > max)
        {
            error = $"A {_kind} gem socket count must be between 0 and {max}, not '{_count}'.";
            return false;
        }

        for (int index = _count; index < AbsoluteMaxCount; index++)
        {
            if (!Read(index).IsOccupied) continue;
            error = $"A {_kind} with {_count} gem sockets cannot hold a gem beyond its last socket.";
            return false;
        }

        error = null;
        return true;
    }

    public GemSocketSet WithTraceabilities(IReadOnlyList<LootTraceability> traceabilities)
    {
        if (traceabilities == null || _count <= 0) return this;
        GemSocketSet updated = this;
        for (int index = 0; index < _count && index < AbsoluteMaxCount && index < traceabilities.Count; index++)
        {
            WeaponGemSocket socket = Read(index);
            if (!socket.IsOccupied) continue;
            LootTraceability trace = traceabilities[index];
            if (!trace.IsPresent) continue;
            updated.Write(index, socket.WithTraceability(trace));
        }

        return updated;
    }

    public bool Equals(GemSocketSet other) =>
        _kind == other._kind && _count == other._count && Same(_socket0, other._socket0) && Same(_socket1, other._socket1) &&
        Same(_socket2, other._socket2) && Same(_socket3, other._socket3) && Same(_socket4, other._socket4);

    public override bool Equals(object obj) => obj is GemSocketSet other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_kind);
        hash.Add(_count);
        for (int index = 0; index < AbsoluteMaxCount; index++) hash.Add(Read(index));
        return hash.ToHashCode();
    }

    private static bool Same(WeaponGemSocket left, WeaponGemSocket right) => left.Equals(right);

    private static WeaponGemSocket At(IReadOnlyList<WeaponGemSocket> sockets, int index) =>
        sockets != null && index < sockets.Count ? sockets[index] : default;

    private WeaponGemSocket Read(int index) => index switch
    {
        0 => _socket0,
        1 => _socket1,
        2 => _socket2,
        3 => _socket3,
        4 => _socket4,
        _ => default
    };

    private void Write(int index, WeaponGemSocket socket)
    {
        switch (index)
        {
            case 0: _socket0 = socket; break;
            case 1: _socket1 = socket; break;
            case 2: _socket2 = socket; break;
            case 3: _socket3 = socket; break;
            case 4: _socket4 = socket; break;
        }
    }
}
