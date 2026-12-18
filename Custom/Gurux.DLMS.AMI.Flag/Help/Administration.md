# Administering FLAG ID manufacturers

Open **FLAG ID directory** in module navigation. This page requires `module.edit` and shows the catalog maintained by the module's cron schedule.

## Finding manufacturers

GXTable shows one summary per FLAG ID, initially 50 FLAG IDs per page. The summary shows the effective default, whether it was chosen automatically or by an administrator, and the manufacturer count. Open a FLAG ID to inspect all its manufacturer alternatives and use their context menus to edit or remove individual records. Single-manufacturer FLAG IDs can be opened in the same way. Paging never splits one FLAG ID across pages.

Select **Only FLAG IDs with multiple manufacturers** to find shared identifiers. Column filters match FLAG ID, manufacturer, postal address, country/region and status together; all manufacturer filters must match the same record. Text filters automatically open matching groups, retaining their complete alternatives and default for context. You can close a matching group manually. Select the outer FLAG ID or manufacturer heading to sort groups; the manufacturer heading uses the effective default name. Headings inside an opened group sort only its alternatives.

## Editing and removing manufacturers

Select a row and open its context menu. **Edit** opens the manufacturer details in a dialog. **Save** commits the changes; **Cancel** discards the draft. The FLAG ID and original source identity remain unchanged even when you edit the company name. Locally edited details survive future scheduled and manual downloads and module restarts. A company-name change in the external source can still create a separate manufacturer identity.

**Remove** opens a confirmation dialog displaying the selected manufacturer's details. Confirming removal hides that manufacturer from the administration table and client lookups. A persistent removal marker prevents later downloads from restoring the same source identity. Canceling leaves the manufacturer unchanged. If you remove the default, automatic selection chooses the most complete remaining manufacturer. If none remain for that FLAG ID, client lookup returns 404. This page does not provide a restore operation.

## Selecting the default

Clients receive the single default manufacturer for a FLAG ID. Initially, automatic selection prefers the record with the most populated information fields. An automatic choice is not necessarily the newest record, since the source provides no timestamps.

Select a different radio button to save that manufacturer as the administrator default immediately. To keep the existing automatic choice permanently, click **Set default**. This button is shown only when the FLAG ID has multiple manufacturers.

Click **Use automatic selection** to clear an administrator default override. The effective default then follows completeness again. This changes default selection only; local detail edits and removal markers remain in effect. Administrator selections are stored in Module Properties and survive successful cron updates, address changes and module restarts.

## Refresh status

The page displays the last refresh attempt and last successful refresh. **Check manually** downloads the manufacturer directory immediately using the same operation as a scheduled run and displays the updated catalog. A failed refresh shows an error while retaining the previous catalog.

If the catalog is empty, select **Check manually**, or configure a cron schedule in AMI and wait for its first successful run. The module does not assign a schedule automatically.
