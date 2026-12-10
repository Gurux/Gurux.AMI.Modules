# Device Importer module

Import meters from CSV or text using an existing AMI device template. Open the module's **Extension** view and select **Confirm import** on the **Import** tab. The importer checks all batches before submitting the job. Use **Preview import** first if you want to review the proposed devices; this step is optional. The result appears on the **Preview** tab. Monitor background jobs on the **Server imports** tab.

Opening the import view, previewing, and importing require `device.add` and `device.view`. Updating existing devices also requires `device.edit`. Loading existing groups requires `devicegroup.view`; creating an optional group requires `devicegroup.add`. The module help endpoint requires `module.view`.

The importer has only a user interface; it does not provide a separate module configuration view. It uses AMI's existing device and group access checks. Confirmed imports are accepted into a persistent server queue and continue after leaving the view or restarting the server. Each batch, its confirmation and job progress are saved together. The Server imports list shows progress, cancellation and reports. Input is encrypted with the host encryption key; no module-specific tables are needed.

[Importing devices](/help#module:Gurux.AMI.Device.Importer:view)
