# Device profiles

Receive sanitized GXC profiles, review them and explicitly create GitHub pull requests for approved sources. AMI owns one versioned GXModuleOperation metadata record per submission through IGXAmiModuleStorage. Immutable GXC files are stored under `<host content root>/App_Data/Gurux.DLMS.AMI.DeviceProfiles`. No InboxPath setting is required.

For deployments that replace host directories, set the optional DeviceProfiles:SourceDirectory to a private persistent volume. All hosts using the same metadata database must share that source directory. Restrict its write permissions to the service identity and administrators; never expose it through static-file mappings.

The default retained count is 100000, configurable from 1 through 1000000. Each GXC remains limited to 2 MiB; there is no four-MiB aggregate source limit. Back up metadata and source files together. Sources and review history are not automatically deleted, including on module removal.

Submission metadata uses only host operation storage and host atomic transactions. The module does not access or import older profile tables, Module Properties queues or filesystem JSON. Keep the matching metadata database and private source files backed up together.

Optional server settings select the GitHub repository and admission limit. The GitHub token belongs in the server secret store. Anonymous upload and receipt-status endpoints also require the host's exact allowlist entries.

Listing, filtering, duplicate checks and quota counts scan source-free metadata through host pages of at most 200 operations. The work grows with the retained queue size; only the requested page is kept in memory and GXC sources are not read.
