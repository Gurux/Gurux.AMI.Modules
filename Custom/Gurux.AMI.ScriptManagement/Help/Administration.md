# Reviewing scripts

Open Script management at `/addin/Gurux.AMI.ScriptManagement` with the module's administrator permissions. The review table loads one page of metadata at a time. Use paging and search to find a submission, then select it to load its source. Verify the source, original filename, author, license, description, AMI compatibility range and the published version being updated before deciding.

Approval immediately publishes to the configured GitHub catalog, preserving the existing workflow. It does not merely stage a later publication. Reject unsuitable submissions with a reason. Publication failures remain available for retry; check the reported outcome before repeating a remote operation. Submitted source is never executed during review or publication.

Completed submissions leave the active queue. Their metadata and immutable source files remain retained for history and coordinated backup. Completed anonymous receipt credentials remain available for 90 days. The queue's default active limit is 100000, configurable from 1 through 1000000, and each source has a 64 KiB UTF-8 byte limit. There is no aggregate 4 MiB source cap or 10000-receipt cap.

Store sources in the default `<host content root>/App_Data/Gurux.AMI.ScriptManagement` directory or configure the optional server setting `ScriptManagement:SourceDirectory`. Every host using the same metadata database must share that private directory. Back up the database and source folder together; preserving one without the other is insufficient to restore reviewed submissions.

This version uses the host operation storage and serializable transaction services exclusively. Previous module tables and module JSON queues are not imported. Back up previous data before switching to this new queue.

If the review list reports HTTP 503, inspect the server log category `Gurux.AMI.ScriptManagement.Storage` for the original exception. The host owns storage initialization, schema preparation and completed credential expiry. Public responses do not disclose SQL or private filesystem details.
