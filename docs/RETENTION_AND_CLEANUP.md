# ORPHAN NODE RETENTION & LIFECYCLE SPECIFICATION

## 1. Node Lifecycle Model

```
[Imported from Subscription]
          ↓
  (Node has SubscriptionNodeSource link)
          ↓
[Subscription Updated / Node Missing from Provider]
          ↓
  (Link removed; OrphanedAt timestamp set to UTC Now)
          ↓
[Grace Retention Window (Default: 7 Days)]
  - Node remains searchable and functional
  - Can be manually tested/connected
          ↓
[Retention Window Expiration (OrphanedAt + RetentionDays <= Now)]
          ↓
  Eligible for Housekeeping Deletion ONLY IF:
  - Not linked to any subscription (`SubscriptionNodeSource`)
  - `IsManual == false`
  - `IsFavorite == false`
  - `Id != ActiveNodeId`
  - `Id != LastKnownWorkingNodeId`
```

---

## 2. Hard Protected Nodes
Under no circumstances are the following nodes pruned by Housekeeping:
1. **Nodes with Active Sources**: Any node mapped in `SubscriptionNodeSource`.
2. **User Favorites (`IsFavorite = 1`)**: User marked nodes are permanently preserved.
3. **Manual Custom Nodes (`IsManual = 1`)**: Custom user nodes are permanently preserved.
4. **Active Connecting Node (`DesiredState.ActiveNodeId`)**: Currently connected node.
5. **Last-Known-Working Node (`DesiredState.LastKnownWorkingNodeId`)**: Fallback safety node.

---

## 3. Subscription Re-sync Safety
If a previously removed node reappears in a refreshed subscription feed:
- `SubscriptionNodeSource` link is recreated.
- `ProxyNode.OrphanedAt` is set back to `NULL`.
- Historical health data and scores are preserved.
