# Importing devices

The view has three tabs: **Import** for input and confirmation, **Preview** for proposed device actions, and **Server imports** for background jobs.

## Prepare and confirm

1. Create a device template in AMI with the required DLMS and security settings.
2. Search for and select the template in the searchable **Device template** dropdown.
3. Choose a batch size, from 10 to 1000 devices per request.
4. Enable **Serial number**, **Meter establishes the connection**, or **Update accessible existing devices by name** as needed.
5. Optionally search for and select an existing batch group in the group dropdown, or enter a new group name. A new group is created only after confirmation. Existing groups require `devicegroup.view`; creating a group requires `devicegroup.add`.
6. Paste input or upload a CSV/TXT file of up to 10 MiB.
7. Optionally select **Preview import** to open the **Preview** tab and review each 50-row page of proposed create or update actions and existing device IDs. All preview rows remain part of the import.
8. On the **Import** tab, select **Confirm import**. If there is no unchanged preview, the importer checks every batch automatically before submitting the job. A validation error or cancellation during checking stops submission; no import job is started. After acceptance, the server continues independently of this page.

Preview is optional and does not save devices or groups or display security keys. An unchanged preview is reused by Confirm import. After changing input or settings, Confirm import checks the updated input automatically. Access and existing devices are checked again before saving. If the server reports a conflict, review the affected devices and select Preview import before confirming again.

## CSV and text format

Do not include a header row. Separate columns with commas or semicolons. Quote fields containing delimiters or line breaks, and double quotation marks inside quoted fields. Blank lines and lines beginning with `#` are ignored.

Column order:

1. Device name, required and unique within the input.
2. Host name or IP address.
3. Port, from 1 through 65535.
4. Optional positive serial number, when **Serial number** is enabled.
5. Server system title, when security and the template's pre-established connection setting are enabled.
6. Optional client system title override, when security is enabled.
7. Optional authentication key override, when security is enabled.
8. Optional block cipher key override, when security is enabled.

Omit host and port when the meter establishes the connection. Client system title, authentication key and block cipher key can be omitted from the end of the row. Use empty placeholders when supplying a later optional field. Omitted or blank fields keep the template values; unset template values are also accepted. Supplied system titles contain 8 bytes in hexadecimal. Supplied keys contain 16 bytes, or 32 bytes for security suite 2. Spaces, colons, and hyphens are allowed in hexadecimal values. Use the meter's configured security values when overriding the template.

Example with serial numbers and pre-established connections disabled, using the template's security values:

```text
Test-1234,localhost,4059
meter-001;192.0.2.10;4059
"Meter, west wing";192.0.2.11;4059
```

## Updates and groups

Names are matched exactly, including capitalization, among devices accessible to the signed-in user. With updates enabled, one match updates that device and no match creates a new device. Multiple matches reject the batch. Create-only imports also reject accessible duplicate names.

Updates require `device.edit` in addition to `device.add` and `device.view`. Updates change the name, DLMS settings, wait time, resend count, media type, and media settings. Existing device templates are retained; new devices use the selected template. Existing groups are preserved; an optional batch group is added.

## Server imports, cancellation and recovery

The server stores the complete confirmed import before acknowledging acceptance. You can leave the page or restart the server after acceptance. Open the **Server imports** tab in this view to inspect recent jobs, refresh progress, cancel further work, or download a report. Active jobs refresh automatically while this view is open. Completed, failed and cancelled jobs remain visible for seven days.

Each batch, its saved device identifiers and the next-batch checkpoint commit in one transaction. After a restart, the worker continues at the first uncommitted batch. An interrupted worker claim may take up to five minutes to expire before work resumes. Each execution attempt has a two-minute batch timeout. A completed batch is never written again just because its response or progress notification was lost.

The account's current status and permissions are reloaded before each batch. A removed or locked account, revoked access, changed device matches, or a failed batch stops the job. Download the partial report and review the saved devices before preparing another import. Completed batches are not rolled back when a later batch fails.

**Cancel** next to a server import persists cancellation and stops further batches. A batch that commits before cancellation remains saved, as do earlier batches and any group created before submission. Leaving the page only stops progress observation; it does not cancel accepted work. The separate Cancel button shown during submission or preview stops that HTTP request only.

If acceptance cannot be confirmed, refresh **Server imports** before starting again. Retrying unchanged input uses the same job identifier while this view is retained. If the page was reloaded, find the accepted job in the server list instead of blindly submitting a new import. Group creation precedes submission; if its response was lost, search for and select the existing group before previewing again.

A durable job may contain up to 10,000 devices in 100 batches, with a total start request of at most 16 MiB. An account may have at most 20 active jobs. Jobs must finish within seven days of acceptance; expired work is stopped when the worker next checks it. Accepted preview tokens are retained long enough for this execution lifetime. Input is encrypted using the host's configured persistent encryption key and overwritten at completion, cancellation or failure. Keep the same host encryption key available after a restart. No module-specific tables are created.

## Checkpoints and reports

**Save checkpoint** still exports original preview tokens and hashes without device settings or security keys. It requires an existing group or no group creation. A checkpoint is useful before acceptance; accepted server imports resume automatically without a checkpoint or the original input file.

To restore an unsubmitted preview, load the original input, make the original template available, then load the checkpoint JSON. The input and template must match the saved hashes. Confirming the restored import submits its batches as a durable server job. Unaccepted preview tokens retain their original one-hour lifetime; current permissions and matching device identities are checked on execution.

Use **Download import report** next to a server import to export its current device names, IDs, create/update actions and confirmed or pending outcomes as CSV. Pending means the job has not confirmed that batch. The report contains no security settings and remains available after completion, cancellation or failure. Reports may also be downloaded while the job is running.

Individual preview and legacy import requests are limited to 16 MiB, 1000 devices and 100 groups. Device names and media types are limited to 64 characters. Settings and media settings are limited to 65536 and 16384 characters. Oversized request bodies return HTTP 413 before import processing.

Older file previews and receipt tables are unsupported. After upgrading, create a new preview; existing devices and groups remain unchanged.

[Module overview](/help#module:Gurux.AMI.Device.Importer)
