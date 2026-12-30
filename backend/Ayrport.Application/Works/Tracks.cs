using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>Why a recording couldn't be used, as the Studio explains it.</summary>
public static class TrackErrors
{
    /// <summary>It can't be read as one MP3 or PCM WAV stream of up to 15 minutes, or its excerpt ends after it.</summary>
    public const string Invalid = "invalid-audio";

    /// <summary>The workspace's storage allowance is used up.</summary>
    public const string Quota = PackageRejections.RetainedQuotaExceeded;

    /// <summary>Something else. Uploading it again may work.</summary>
    public const string Failed = PackageRejections.ProcessingFailed;
}

public enum TrackSave { Saved, Empty, TooLarge }

/// <summary>Where an uploaded recording waits for the processor.</summary>
public interface ITrackFiles
{
    /// <summary>Recordings can be stored here.</summary>
    bool Enabled { get; }

    /// <summary>Recordings can be stored and processed here.</summary>
    bool Accepts { get; }

    /// <summary>Streams the upload to storage, up to <paramref name="maxBytes"/>, without a copy on the server's disk.</summary>
    Task<TrackSave> SaveUploadAsync(Guid trackId, Stream upload, long maxBytes, CancellationToken ct = default);

    Task DeleteTemporaryAsync(Guid trackId, CancellationToken ct = default);

    /// <summary>A part of a stored recording as an MP3 of its own; null when the recording ends before it does.</summary>
    Task<byte[]?> CutAsync(Guid trackId, long bytes, int startSeconds, int durationSeconds, CancellationToken ct = default);

    Task SaveTrackAsync(Guid id, byte[] mp3, CancellationToken ct = default);
}
