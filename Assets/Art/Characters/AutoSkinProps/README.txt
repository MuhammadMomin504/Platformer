AUTO-SKIN PROPS
===============

Drop a static (unrigged) mesh FBX or OBJ in this folder and it is automatically skinned to the base
character's skeleton (Assets/Art/Characters/character_animations_01.fbx) and added to the prop library.
No rigging needed.

For a prop that fits with no extra steps:
  - Model it on top of the base character as it looks when its FBX is opened (its default pose).
  - Export it in the same space as the base character: same origin, scale and axes.

Then open Tools > Open Character Customisation Tool > Props & Accessories, tick the prop, and click Apply Swap.

To fit a mesh that was not modelled on the character, or to change how it bends:
  1. Drag the FBX into "Auto-skin mesh" in the Character Customisation window.
  2. Pick a Mode:
       Smooth          - bends with the body like cloth (cape, robe, scarf, gloves)
       Rigid           - the whole prop follows one bone (helmet, glasses, sword)
       Rigid Per Piece - each separate piece follows its own bone (belt with pouches, armour plates)
  3. Optionally click "Place in Scene", then move, rotate and scale the prop on the stand-in character.
  4. Click "Bake & Add".

Settings are saved in the FBX's import settings, so re-importing or replacing the FBX re-bakes it the same way.
Deleting the FBX removes the prop from the library.
