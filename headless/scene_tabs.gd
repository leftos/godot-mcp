extends RefCounted
## A TabContainer of a scene opened headless: its stored current tab put back on its tab bar, and
## the bar's current tab stored back on the container before a save.


## Sets the current tab of node, when a TabContainer, to the current_tab the record at index of
## state stores, through its tab bar: out of the tree TabContainer.set_current_tab only keeps the
## value for entering the tree, its getter reads the bar on 4.7.2 (tab_container.cpp L692-703) and
## the kept value on 4.8 (L724-735), and the bar's first add_tab makes tab 0 current
## (tab_bar.cpp L1428-1429), so pack would save 0.
static func restore_current(node: Node, state: SceneState, index: int) -> void:
	var tabs := node as TabContainer
	if tabs == null:
		return
	for pair in state.get_node_property_count(index):
		if state.get_node_property_name(index, pair) != "current_tab":
			continue
		var value: Variant = state.get_node_property_value(index, pair)
		var current: int = current_tab_of(tabs)
		var in_range: bool = value is int and value >= 0 and value < tabs.get_tab_count()
		# A value out of range is left alone, as the tab bar would refuse it; one the bar already
		# holds too, since setting it again moves the bar's previous tab (tab_bar.cpp L832-833).
		if in_range and value != current:
			_set_current_quietly(tabs, value)
		else:
			store_current(tabs)
		return


## Sets tabs' current tab with its signals blocked: tab_changed would run TabContainer's _repaint at
## once out of the tree, which the engine's own out-of-tree paths defer (tab_container.cpp L499-500,
## L616-617), and so change the pages' visibility the scene stores.
static func _set_current_quietly(tabs: TabContainer, value: int) -> void:
	var bar: TabBar = tabs.get_tab_bar()
	bar.set_block_signals(true)
	bar.current_tab = value
	bar.set_block_signals(false)
	store_current(tabs)


## The current tab tabs' tab bar holds: what TabContainer.current_tab reads out of the tree on
## 4.7.2 (tab_container.cpp L701-703) and what a set's read-back takes on 4.8 (L734-736).
static func current_tab_of(tabs: TabContainer) -> int:
	return tabs.get_tab_bar().current_tab


## Gives tabs the current tab its bar holds, when tabs' own property reads another: out of the
## tree on 4.8 TabContainer.current_tab reads the value kept for entering the tree
## (tab_container.cpp L734-736), which a page moved, inserted or deleted changes only on the bar,
## so pack would save the old index. On 4.7.2 the property reads the bar, so nothing changes.
## Through ClassDB, which reaches the container's own property, where Object.get and set ask a
## script first (4.7.2 core/object/object.cpp L239-245, L319-326) and a script member named
## current_tab takes them.
static func store_current(tabs: TabContainer) -> void:
	var current: int = current_tab_of(tabs)
	if ClassDB.class_get_property(tabs, "current_tab") != current:
		ClassDB.class_set_property(tabs, "current_tab", current)


## Gives each TabContainer under root the current tab its bar holds, so pack stores the bar's page.
static func store_currents(root: Node) -> void:
	var containers: Array[Node] = root.find_children("*", "TabContainer", true, false)
	if root is TabContainer:
		containers.append(root)
	for node: Node in containers:
		store_current(node as TabContainer)


## Whether property is a TabContainer tab_N/<name> property whose tab index is at or past the
## container's tab count: 4.8's get reads it through TabBar's getter, which logs an index error
## (4.8 tab_container.cpp L1435 enables the helper's out-of-bounds reads), where 4.7.2's get
## returned null.
static func is_past_tabs(tabs: TabContainer, property: String) -> bool:
	if not property.begins_with("tab_"):
		return false
	var rest: String = property.trim_prefix("tab_")
	var index_text: String = rest.get_slice("/", 0)
	if not rest.contains("/") or not index_text.is_valid_int():
		return false
	return index_text.to_int() >= tabs.get_tab_count()
