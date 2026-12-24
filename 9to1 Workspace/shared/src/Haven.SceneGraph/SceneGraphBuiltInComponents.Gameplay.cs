using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.SceneGraph;

public static partial class SceneGraphBuiltInCatalog
{
    private static readonly SceneGraphComponentDefinition[] InventoryComponents =
    [
        ComponentCore(
            "9to1.inventory.inventory", "Inventory", SceneGraphCategories.Inventory,
            "A bounded container of item stacks with add, remove, transfer, sort and query operations.",
            "box",
            [
                Int("Capacity", 20, "Maximum number of distinct stacks.", "Container", 1, 500),
                Num("MaximumWeight", 100, "Maximum total weight; zero means unlimited.", "Container", 0, 1_000_000),
                Array("Stacks", SceneGraphValueType.Struct(
                    Field("itemDefinitionId", SceneGraphValueType.String(96), "Item definition or prefab id."),
                    Field("displayName", SceneGraphValueType.String(80), "Item label."),
                    Field("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Stack quantity."),
                    Field("weight", SceneGraphValueType.Number(0), "Weight per item."),
                    Field("tags", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Item classification tags.")), null,
                    "Current stacks. Runtime-managed; edit through AddItem, RemoveItem and TransferTo.", "Runtime", 500),
                Num("TotalWeight", 0, "Current total stack weight.", "Runtime", runtime: true, min: 0),
                Int("FreeSlots", 20, "Remaining stack slots.", "Runtime", runtime: true, min: 0),
                Bool("SortByWeight", false, "Sort stacks by weight after mutations.", "Container")
            ],
            [
                Method("AddItem", "Add an item stack, merging into an existing compatible stack when possible.", [
                    Param("itemDefinitionId", SceneGraphValueType.String(96), "Item definition or prefab id."),
                    Param("displayName", SceneGraphValueType.String(80), "Item label."),
                    Param("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Quantity to add."),
                    Param("weight", SceneGraphValueType.Number(0), "Weight per item.", 0.0, false)], SceneGraphValueType.Boolean()),
                Method("RemoveItem", "Remove quantity from a matching stack.", [
                    Param("itemDefinitionId", SceneGraphValueType.String(96), "Item definition or prefab id."),
                    Param("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Quantity to remove.")], SceneGraphValueType.Boolean()),
                Method("CountItem", "Count total quantity of an item in the inventory.", [
                    Param("itemDefinitionId", SceneGraphValueType.String(96), "Item definition or prefab id.")], SceneGraphValueType.IntegerValue(0, 1_000_000)),
                Method("HasItem", "Report whether at least the requested quantity is present.", [
                    Param("itemDefinitionId", SceneGraphValueType.String(96), "Item definition or prefab id."),
                    Param("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Required quantity.", 1, false)], SceneGraphValueType.Boolean()),
                Method("TransferTo", "Move an item stack to another inventory component in the same scene.", [
                    Param("targetInventory", SceneGraphValueType.ComponentReference(), "Target inventory component reference."),
                    Param("itemDefinitionId", SceneGraphValueType.String(96), "Item definition or prefab id."),
                    Param("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Quantity to move.")], SceneGraphValueType.Boolean()),
                Method("Clear", "Remove every stack from the inventory.")
            ],
            [
                Event("OnItemAdded", "Raised after a stack is added.", Payload("itemId", SceneGraphValueType.String(96), "Item definition id."), Payload("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Added quantity.")),
                Event("OnItemRemoved", "Raised after a stack is removed.", Payload("itemId", SceneGraphValueType.String(96), "Item definition id."), Payload("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Removed quantity.")),
                Event("OnInventoryChanged", "Raised after any inventory mutation."),
                Event("OnInventoryFull", "Raised when an add operation runs out of slots or weight.")
            ],
            ["inventory", "container", "items", "storage"],
            "Inventory owns storage and transfer operations only. Item defines what an item is; Equipment decides what is equipped; Item_Pickup connects world entities to an inventory.",
            InventoryFeature),

        ComponentCore(
            "9to1.inventory.item", "Item", SceneGraphCategories.Inventory,
            "Item identity, weight, stack limit, rarity and use metadata shared by inventory, pickup and crafting.",
            "bookmark",
            [
                Str("ItemDefinitionId", "", "Stable item definition or prefab id.", "Identity", 96),
                Str("DisplayName", "Item", "User-facing item name.", "Identity", 80),
                Str("Description", "A usable item.", "User-facing item description.", "Identity", 280),
                Int("MaxStackSize", 1, "Maximum quantity in one stack.", "Stacking", 1, 9999),
                Num("Weight", 1, "Weight per unit.", "Properties", 0, 10_000, "kg"),
                Enum("Rarity", "Common", ["Common", "Uncommon", "Rare", "Epic", "Legendary"], "Item rarity tier.", "Properties"),
                Array("Tags", SceneGraphValueType.String(32), [], "Item classification tags.", "Properties", 30),
                Array("UsableBy", SceneGraphValueType.String(32), [], "Optional tags of entities allowed to use this item.", "Use", 30),
                Int("UseCharges", 0, "Remaining use charges; zero means unlimited.", "Use", 0, 9999),
                Bool("Consumable", false, "Whether using the item consumes one charge or stack unit.", "Use")
            ],
            [
                Method("CanUse", "Check whether an entity tag set may use this item.", [Param("userTags", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Tags of the user.")], SceneGraphValueType.Boolean()),
                Method("Use", "Consume one charge or stack unit.", [Param("userTags", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Tags of the user.")], SceneGraphValueType.Boolean()),
                Method("Recharge", "Restore use charges.", [Param("charges", SceneGraphValueType.IntegerValue(0, 9999), "Charges to restore.")])
            ],
            [
                Event("OnUsed", "Raised when the item is used.", Payload("remainingCharges", SceneGraphValueType.IntegerValue(0, 9999), "Charges left.")),
                Event("OnUseDenied", "Raised when a use is refused.", Payload("reason", SceneGraphValueType.String(80), "Refusal reason."))
            ],
            ["item", "inventory", "pickup", "metadata"],
            "Item is shared item metadata and use-charge behaviour. Weapons, health and other capabilities are composed onto the same entity rather than encoded into the item.",
            InventoryFeature),

        ComponentCore(
            "9to1.inventory.item-stack", "Item_Stack", SceneGraphCategories.Inventory,
            "Quantity and stacking rules for a collectable entity.",
            "layers",
            [
                Str("ItemDefinitionId", "", "Stable item definition or prefab id.", "Stack", 96),
                Int("Quantity", 1, "Items represented by this stack.", "Stack", 1, 9999),
                Int("MaximumQuantity", 99, "Largest quantity this stack can hold.", "Stack", 1, 9999),
                Bool("FitsInSingleSlot", true, "Whether the whole stack occupies one inventory slot.", "Stack")
            ],
            [
                Method("Add", "Increase quantity without exceeding MaximumQuantity.", [Param("amount", SceneGraphValueType.IntegerValue(1, 9999), "Quantity to add.")], SceneGraphValueType.IntegerValue(0, 9999)),
                Method("Split", "Split off up to the requested quantity.", [Param("amount", SceneGraphValueType.IntegerValue(1, 9999), "Quantity to split.")], SceneGraphValueType.IntegerValue(0, 9999)),
                Method("MergeFrom", "Merge as much as possible from another stack.", [Param("otherQuantity", SceneGraphValueType.IntegerValue(1, 9999), "Quantity available in the other stack.")], SceneGraphValueType.IntegerValue(0, 9999))
            ],
            [
                Event("OnQuantityChanged", "Raised when quantity changes.", Payload("quantity", SceneGraphValueType.IntegerValue(0, 9999), "New quantity.")),
                Event("OnEmptied", "Raised when quantity reaches zero.")
            ],
            ["item", "stack", "pickup", "quantity"],
            "Item_Stack owns quantity arithmetic for a collectable entity. It does not move items into inventories; Item_Pickup or a script binds collection to Inventory.AddItem.",
            InventoryFeature),

        ComponentCore(
            "9to1.inventory.item-pickup", "Item_Pickup", SceneGraphCategories.Inventory,
            "Collectable behaviour that transfers an item stack into a nearby inventory and despawns or disables the pickup.",
            "square-plus",
            [
                Str("ItemDefinitionId", "", "Stable item definition or prefab id.", "Pickup", 96),
                Str("DisplayName", "Item", "Pickup label shown by UI.", "Pickup", 80),
                Int("Quantity", 1, "Quantity granted on pickup.", "Pickup", 1, 9999),
                Num("PickupRadius", 150, "Radius within which an inventory can collect this pickup.", "Pickup", 1, 10_000, "cm"),
                Bool("AutoCollect", false, "Collect automatically when an eligible collector enters radius.", "Pickup"),
                Array("CollectorTags", SceneGraphValueType.String(32), [], "Tags required on a collecting entity.", "Pickup", 20),
                Bool("DestroyOnCollect", false, "Disable the pickup entity after collection.", "Pickup"),
                Bool("Collected", false, "Whether this pickup has already been collected.", "Runtime", runtime: true),
                Str("CollectedBy", "", "Entity id that collected this pickup.", "Runtime", 128, runtime: true)
            ],
            [
                Method("CanCollect", "Check whether an entity is eligible and within radius.", [Param("collectorEntityId", SceneGraphValueType.EntityReference(), "Entity attempting collection.")], SceneGraphValueType.Boolean()),
                Method("Collect", "Grant the pickup quantity to a target inventory.", [
                    Param("collectorEntityId", SceneGraphValueType.EntityReference(), "Collecting entity."),
                    Param("targetInventory", SceneGraphValueType.ComponentReference(), "Inventory component reference.")], SceneGraphValueType.Boolean()),
                Method("ResetPickup", "Make the pickup available again.")
            ],
            [
                Event("OnCollected", "Raised after a successful collection.", Payload("collectorEntityId", SceneGraphValueType.EntityReference(), "Collecting entity."), Payload("quantity", SceneGraphValueType.IntegerValue(1, 9999), "Granted quantity.")),
                Event("OnCollectDenied", "Raised when collection is attempted but refused.", Payload("reason", SceneGraphValueType.String(80), "Refusal reason."))
            ],
            ["pickup", "inventory", "collect", "world"],
            "Item_Pickup connects world proximity to an Inventory component. It does not duplicate item metadata; bind its OnCollected event to UI or Sound components for feedback.",
            InventoryFeature),

        ComponentCore(
            "9to1.inventory.equipment", "Equipment", SceneGraphCategories.Inventory,
            "Named equipment slots backed by item entities, with equip, unequip and slot query operations.",
            "shield",
            [
                Array("Slots", SceneGraphValueType.Struct(
                    Field("slotName", SceneGraphValueType.String(32), "Slot name such as Primary, Secondary or Head."),
                    Field("acceptedTags", SceneGraphValueType.Array(SceneGraphValueType.String(32)), "Tags an item must carry to fit this slot."),
                    Field("equippedItemId", SceneGraphValueType.String(128), "Currently equipped entity id."),
                    Field("equippedComponentId", SceneGraphValueType.String(128), "Currently equipped component id.")), null,
                    "Equipment slot definitions and current occupants.", "Equipment", 16),
                Bool("AutoEquipOnPickup", false, "Equip compatible items automatically when collected.", "Equipment"),
                Str("ActiveSlot", "", "Slot currently selected for use.", "Runtime", 32, runtime: true)
            ],
            [
                Method("Equip", "Equip an item entity into a named slot.", [
                    Param("slotName", SceneGraphValueType.String(32), "Slot to fill."),
                    Param("itemEntityId", SceneGraphValueType.EntityReference(), "Item entity to equip.")], SceneGraphValueType.Boolean()),
                Method("Unequip", "Remove the current occupant of a slot.", [Param("slotName", SceneGraphValueType.String(32), "Slot to clear.")], SceneGraphValueType.Boolean()),
                Method("GetEquipped", "Return the equipped item entity id for a slot.", [Param("slotName", SceneGraphValueType.String(32), "Slot to query.")], SceneGraphValueType.EntityReference()),
                Method("SetActiveSlot", "Select the active slot.", [Param("slotName", SceneGraphValueType.String(32), "Slot to activate.")], SceneGraphValueType.Boolean())
            ],
            [
                Event("OnEquipped", "Raised when an item is equipped.", Payload("slotName", SceneGraphValueType.String(32), "Slot name."), Payload("itemEntityId", SceneGraphValueType.EntityReference(), "Equipped item entity.")),
                Event("OnUnequipped", "Raised when a slot is cleared.", Payload("slotName", SceneGraphValueType.String(32), "Slot name."), Payload("itemEntityId", SceneGraphValueType.EntityReference(), "Removed item entity.")),
                Event("OnActiveSlotChanged", "Raised when the active slot changes.", Payload("slotName", SceneGraphValueType.String(32), "New active slot."))
            ],
            ["equipment", "inventory", "slots", "weapon"],
            "Equipment owns slot assignment only. A weapon component remains on the item entity and works identically whether held by a player, NPC, turret or vehicle mount.",
            InventoryFeature,
            dependencies: [Requires("9to1.inventory.item", reason: "Equipment slots accept item metadata and tags.")]),


    ];
}
