using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class MetadataEditorViewModel(
    IMetadataEditorService service,
    IDebounceScheduler scheduler,
    IUiStringProvider strings,
    IMetadataEditorRegistry? registry = null)
    : ObservableObject, IMetadataEditorFlushable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _delayCancellation;
    private Task _pendingSave = Task.CompletedTask;
    private long _version;
    private long _revision;
    private bool _dirty;
    private bool _suppressChanges;
    private bool _registered;

    [ObservableProperty]
    public partial MetadataOwner? Owner { get; private set; }

    [ObservableProperty]
    public partial string? DisplayName { get; set; }

    [ObservableProperty]
    public partial TaxonomyTermDto? Series { get; private set; }

    [ObservableProperty]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    public ObservableCollection<TaxonomyTermDto> Authors { get; } = [];

    public ObservableCollection<TaxonomyTermDto> Tags { get; } = [];

    public long CurrentVersion => _version;

    public bool HasPendingChanges => _dirty || IsSaving;

    public event Action<MetadataOwner>? Saved;

    public async Task LoadAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        RegisterEditor();

        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            if (Owner == owner)
            {
                return;
            }

            await FlushAsync(cancellationToken);
            MetadataDocument? document = await service.LoadAsync(owner, cancellationToken);
            if (isCurrent?.Invoke() == false)
            {
                return;
            }

            Owner = owner;
            if (document is null)
            {
                ApplyEmpty();
                ErrorMessage = strings.Get(UiTextKey.MetadataEditorMissingDocument);
                return;
            }

            ApplyDocument(document);
            ErrorMessage = string.Empty;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public async Task ReloadAsync(
        MetadataOwner owner,
        CancellationToken cancellationToken,
        Func<bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        RegisterEditor();
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            await FlushAsync(cancellationToken);
            MetadataOwner? ownerBeforeLoad = Owner;
            long revisionBeforeLoad = _revision;
            MetadataDocument? document = await service.LoadAsync(
                owner,
                cancellationToken);
            if (isCurrent?.Invoke() == false
                || Owner != ownerBeforeLoad
                || ownerBeforeLoad != owner
                || _revision != revisionBeforeLoad)
            {
                return;
            }

            Owner = owner;
            if (document is null)
            {
                ApplyEmpty();
                ErrorMessage = strings.Get(UiTextKey.MetadataEditorMissingDocument);
                return;
            }

            ApplyDocument(document);
            ErrorMessage = string.Empty;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        CancelDelay();
        await _pendingSave.WaitAsync(cancellationToken);
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            if (_dirty && Owner is not null)
            {
                MetadataSaveResult result = await SaveCurrentAsync(
                    Owner,
                    _version,
                    cancellationToken);
                if (!result.Succeeded)
                {
                    throw new MetadataFlushFailedException(result.ErrorCode);
                }
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public void ApplyTaxonomySelection(
        TaxonomyKind kind,
        IReadOnlyList<TaxonomyTermDto> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        TaxonomyTermDto[] normalized = terms
            .Where(term => term.Kind == kind)
            .DistinctBy(term => term.Id)
            .ToArray();
        bool changed = kind switch
        {
            TaxonomyKind.Author => !Authors
                .Select(term => term.Id)
                .SequenceEqual(normalized.Select(term => term.Id)),
            TaxonomyKind.Series => Series?.Id
                != normalized.LastOrDefault()?.Id,
            TaxonomyKind.Tag => !Tags
                .Select(term => term.Id)
                .SequenceEqual(normalized.Select(term => term.Id)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        _suppressChanges = true;
        try
        {
            switch (kind)
            {
                case TaxonomyKind.Author:
                    Replace(Authors, normalized);
                    break;
                case TaxonomyKind.Series:
                    Series = normalized.LastOrDefault();
                    break;
                case TaxonomyKind.Tag:
                    Replace(Tags, normalized);
                    break;
            }
        }
        finally
        {
            _suppressChanges = false;
        }

        if (changed)
        {
            MarkDirtyAndSchedule();
        }
    }

    partial void OnDisplayNameChanged(string? value)
    {
        _ = value;
        MarkDirtyAndSchedule();
    }

    private void MarkDirtyAndSchedule()
    {
        if (_suppressChanges || Owner is null)
        {
            return;
        }

        _dirty = true;
        _revision++;
        CancelDelay();
        _delayCancellation = new CancellationTokenSource();
        MetadataOwner capturedOwner = Owner;
        long capturedVersion = _version;
        _pendingSave = DebounceAndSaveAsync(
            capturedOwner,
            capturedVersion,
            _delayCancellation.Token);
    }

    private void RegisterEditor()
    {
        if (!_registered && registry is not null)
        {
            registry.Register(this);
            _registered = true;
        }
    }

    private async Task DebounceAndSaveAsync(
        MetadataOwner capturedOwner,
        long capturedVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            await scheduler.DelayAsync(SaveDelay, cancellationToken);
            await _saveGate.WaitAsync(cancellationToken);
            try
            {
                if (_dirty
                    && Owner == capturedOwner
                    && _version == capturedVersion)
                {
                    _ = await SaveCurrentAsync(
                        capturedOwner,
                        capturedVersion,
                        cancellationToken);
                }
            }
            finally
            {
                _saveGate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<MetadataSaveResult> SaveCurrentAsync(
        MetadataOwner owner,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        long capturedRevision = _revision;
        IsSaving = true;
        try
        {
            MetadataSaveResult result = await service.SaveAsync(
                owner,
                new MetadataUpdate(
                    DisplayName,
                    Authors.Select(term => term.Id).ToArray(),
                    Series?.Id,
                    Tags.Select(term => term.Id).ToArray(),
                    expectedVersion),
                cancellationToken);
            if (result.Succeeded)
            {
                _version = result.CurrentVersion;
                if (_revision == capturedRevision)
                {
                    _dirty = false;
                }

                ErrorMessage = string.Empty;
                Saved?.Invoke(owner);
                return result;
            }

            if (result.ErrorCode == "metadata.version_conflict")
            {
                MetadataDocument? latest = await service.LoadAsync(
                    owner,
                    cancellationToken);
                if (latest is not null)
                {
                    ApplyDocument(latest);
                }

                ErrorMessage = strings.Get(
                    UiTextKey.MetadataEditorVersionConflict);
                return result;
            }

            ErrorMessage = strings.Get(UiTextKey.MetadataEditorSaveFailed);
            return result;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void ApplyDocument(MetadataDocument document)
    {
        _suppressChanges = true;
        try
        {
            DisplayName = document.DisplayName;
            Replace(Authors, document.Authors);
            Series = document.Series;
            Replace(Tags, document.Tags);
            _version = document.Version;
            _dirty = false;
        }
        finally
        {
            _suppressChanges = false;
        }
    }

    private void ApplyEmpty()
    {
        _suppressChanges = true;
        try
        {
            DisplayName = null;
            Authors.Clear();
            Series = null;
            Tags.Clear();
            _version = 0;
            _dirty = false;
        }
        finally
        {
            _suppressChanges = false;
        }
    }

    private void CancelDelay()
    {
        CancellationTokenSource? cancellation = _delayCancellation;
        _delayCancellation = null;
        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    private static void Replace(
        ObservableCollection<TaxonomyTermDto> target,
        IEnumerable<TaxonomyTermDto> values)
    {
        target.Clear();
        foreach (TaxonomyTermDto value in values.DistinctBy(term => term.Id))
        {
            target.Add(value);
        }
    }
}
