# Script management

Receive C# scripts, review their source and publish approved submissions to the Gurux AMI GitHub catalog. Approval publishes immediately, as before. Submitted code is never executed by this module.

AMI stores versioned submission metadata and hashed receipt credentials in separate host-owned operation rows. Immutable script source files use server-generated GUID filenames such as `<guid>.source`; the original `.cs` or `.csx` filename remains in the metadata. The default private directory is `<host content root>/App_Data/Gurux.AMI.ScriptManagement`.

Set the optional server setting `ScriptManagement:SourceDirectory` to an absolute private persistent directory when deployments replace the host content directory. Hosts sharing the metadata database must use the same source folder. Restrict its write permissions to the service identity and administrators, and keep it outside static web content. Coordinate database and source-folder backups so restored metadata has its matching source files.

The default active queue limit is 100000 submissions, configurable from 1 through 1000000. Each script is limited to 64 KiB of UTF-8 bytes. There is no 4 MiB aggregate source limit or 10000-receipt cap. Completed submissions retain their metadata and source files but leave the active queue. Completed receipt credentials are retained for 90 days.

The host initializes operation storage before each durable request. The module uses only host storage and serializable transaction services; legacy tables and module JSON queues are not read or imported. This storage version starts a new module-owned queue.

Configure the GitHub user and token in the existing AMI module configuration. The host encrypts the saved token, and only the server decrypts it for an explicit approval/publication operation. Tests use simulated GitHub responses and do not publish to the live catalog.
