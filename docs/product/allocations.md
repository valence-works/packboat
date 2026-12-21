# Database allocation identity

A workspace operator needs to tell when two consumers use the same server and when they use the same data. The agreed default is an independent allocation for each consumer. A database assignment belongs to a deployment. The version contains a requirement, a suggested name and an input convention.

    Resources → server → database → allocation ID, physical name and scoped users
    Application → connection → database and allocated identity
    Review change → current database, proposed database and unaffected consumers

The server launch and volume identify the owner of the data. A stable allocation identifies the physical database on that server. A binding identifies one consumer relationship. Credential rotation keeps the binding and database intact. Returning to a previous scope recovers its previous physical name and allocation ID. A new private allocation has a separate random suffix even if two display names match. Existing database names are preserved.

Read old journals without rewriting the files. Validate the resource member, exact launch, volume and recorded physical name before reconstructing identity. Refuse changes that cannot establish ownership. A receipt with ambiguous ownership needs operator review. No copy, data migration or server change is implied. A name alone never authorizes selecting another consumer's allocation.

The operator can cancel a change and keep the current service. Prove the existing write/read, scoped role, rotation, rebind, restore, retention and removal checks on disposable Docker. Check both populated portal stores. The runner journal holds the binding, so the allocation change needs no new portal database table. Cross-application grants and their lifetime are a separate decision.
