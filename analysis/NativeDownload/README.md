# Native ESO acquisition utility

This standalone .NET 10 CLI implements the bounded SODA acquisition in P-0008. It contacts the ESO archive only when `fetch` is explicitly invoked. `request` only prints the frozen endpoint URL, and `self-test` uses synthetic in-memory data.

From the repository root:

```powershell
rtk dotnet run --project analysis/NativeDownload/Truth.NativeDownload.csproj -c Release -- request
rtk dotnet run --project analysis/NativeDownload/Truth.NativeDownload.csproj -c Release -- self-test
rtk dotnet run --project analysis/NativeDownload/Truth.NativeDownload.csproj -c Release -- fetch analysis/NativeDownload/output/native-cutout.fits
```

Create the output directory first. The CLI refuses to overwrite an existing FITS file, follows no redirects, caps streamed response bodies at 8 MiB, enforces declared length, checks FITS primary-header cards and 2880-byte length alignment, then atomically renames the completed temporary file. It writes a JSON sidecar with the exact request, UTC interval, HTTP status, content type, size, SHA-256, and any bounded error diagnostic. A rejected or interrupted body is deleted; the sidecar remains.

`--endpoint` is restricted to loopback HTTP(S) addresses so synthetic HTTP-server tests cannot redirect the registered request to another remote service. The HTTP Range fallback from P-0008 is not implemented here: the 64 MiB ceiling and required synchronized DATA/STAT/DQ cutout reconstruction need FITS layout-aware range planning. No parent-cube transfer is attempted.

The successful FITS response is an archive-generated cutout, not yet validated for P-0008 spatial membership, channel selection, image synchronization, WCS, units or extraction counts. Those checks belong to the separately preregistered extraction step.

## Acquisition-attempt note

The first CLI draft serialized the SODA circle and band with comma separators and expressed the circle radius in arcseconds. The coordinator's third permitted SODA attempt exposed that request-construction error. The implementation now sends the circle as `RA DEC radius-degrees` (`0.000888888888888889`) and the band as two space-separated metre bounds. No further ESO attempt is authorized by the P-0008 three-attempt budget. The Range alternative is not implemented; an initial coordinator probe received HTTP 416 with `Content-Range: bytes */-1`, so no validated total size/range is available.
