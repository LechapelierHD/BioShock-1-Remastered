from test.bases import WorldTestBase

from .. import BioShockWorld


class BioShockTestBase(WorldTestBase):
    game = "BioShock"
    world: BioShockWorld
