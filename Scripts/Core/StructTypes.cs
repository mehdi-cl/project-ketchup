namespace Ketchup;

public enum StructKind : byte { Wall, Door, Window, Fence, Bars, WoodBarricade, Sandbags, BarbedWire }

/// <summary>Matériau des murs (détermine la face sud et le chapeau).</summary>
public enum WallMat : byte { Brick, Plaster, Concrete, Office }

public enum StructState : byte { Intact, Damaged, Destroyed }

/// <summary>DiagUp : mur en diagonale « / » (du coin bas-gauche au coin haut-droit de la cellule) ; DiagDown : « \ ».</summary>
public enum StructVariant : byte { None, Elevator, ExitDoor, Shopfront, DiagUp, DiagDown }

public enum BuildingType : byte { Hospital, Police, Office, Shop, Apartment, Warehouse }
