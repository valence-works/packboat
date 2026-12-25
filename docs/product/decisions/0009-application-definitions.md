# 0009 · Reusable application definitions

**Status** · The owner chose an internal, versioned Packboat composition on 21 December 2026.

Packboat owns the editable application graph. One image is a one-service graph. Score can describe individual workloads and ACS owns portable application bundles with optional product extensions. Importers should preserve source identity and report anything they cannot faithfully represent. Editing Score directly would need a companion store for application relationships. Making ACS the editor would require agreeing on a topology extension first. No additional public file format is proposed. (Update, 25 December 2026: a file format is now being designed as part of [settings per environment](../roadmap.md#order-of-work). It needs owner approval.)

An immutable version describes named services, image identities, settings, secret names, endpoint and storage requirements, connections and logical resources. A deployment selects an exact version and supplies target-local choices. A review binds the selection and those choices to the authorized operator and target. Saving another version must leave previous versions, reviews of explicitly pinned versions and running deployments alone. A running Docker receipt lacks the original inputs and must never be treated as an editable definition.

## First local journey

An operator has configured one image or a connected graph and wants to reuse it. Keep the existing quick path. Offer **Save version** next to **Review deployment**. Show what stays private, require inspected images, and keep the draft in place on save or error.

    Applications
      Deploy an image    Compose application
      Saved applications   Harbor Notes · v2     Open version
      Running applications and controls
    Editor
      Application name    Saved version    Save version    Review deployment
      Services and connections             Settings and deployment inputs

Opening a version restores its graph. Prompt for secret values, named storage and compatible resource assignments. Changes to reusable settings need a new version before review. Editing only deployment inputs keeps the pinned version. Cancel returns to Applications. Conflicting saves must preserve the draft and the latest version. A fresh workspace needs no empty library. Keep editing and access to stored defaults with workspace deployment managers.

Prove the journey with an authenticated browser, keyboard actions and a narrow layout. Check that saving never starts a service, reloading loses transient inputs, later edits leave the first version intact, deployment uses the reviewed pins, and stale saves and other organizations cannot overwrite them. Keep existing unversioned deployments and quick deployment functional.
