# FLAG ID directory

The module maintains manufacturer information from the public DLMS FLAG ID directory. Configure a cron schedule for this module using AMI module scheduling. Each successful scheduled run imports new records and updates known manufacturer details.

Manufacturer information and administrator default selections are stored as JSON in AMI's existing Module Properties table. Startup loads an in-memory dictionary. Client lookups use that dictionary without reading the database. A failed refresh keeps the last successful catalog available.

The read-only public lookup supports either a FLAG ID or an exact company name:

```http
GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/lookup?flagId=TII
GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/lookup?name=Pal%20Mohan%20Electronics%20Pvt%20Ltd
```

An AMI administrator must approve this endpoint using the module list's **Anonymous access** action before anonymous callers can use it. On older hosts, add `GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/lookup` to `Modules:AnonymousEndpoints` and restart the host/module. Other module endpoints retain their existing policies.

Supply exactly one criterion. Both searches return an array: FLAG ID selects the current default manufacturer; name returns all exact matches across FLAG IDs and manufacturer alternatives. Name matching ignores case and normalizes Unicode compatibility and whitespace. It does not match partial names. Encode company names as URL query values. Invalid, repeated or ambiguous criteria return 400; unknown manufacturers return 404; startup without an initialized catalog returns 503. Names are limited to 4096 characters. Public lookups use cached committed data and never return refresh errors or administrator selection metadata.

Authenticated clients with `module.view` can retrieve the default manufacturer using:

`GET /api/modules/Gurux.DLMS.AMI.Flag/manufacturers/{flagId}`

For example, replace `{flagId}` with `TII`. The response includes the company name, address, postal code, city, country, region, URL and status when available. Invalid FLAG IDs return 400 and unknown valid IDs return 404.

Some FLAG IDs have multiple manufacturer records. The module initially chooses the most complete record. Administrators can select and save a different default in the FLAG ID directory page. The source has no update timestamps, so the automatic choice is not described as the newest record.

The administrator page requires `module.edit`. It shows alternatives, defaults and refresh status. Saved defaults survive cron updates and module restarts.
