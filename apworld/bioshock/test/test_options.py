from . import BioShockTestBase


class TestDefault(BioShockTestBase):
    """Default options generate and are beatable."""


class TestMachines(BioShockTestBase):
    options = {"location_scope": "plus_safes", "shop_checks": 3, "shop_price_min": 5, "shop_price_max": 20,
               "shop_inflation": 30, "progression_in_machines": True}

    def test_prices_in_range_of_inflation(self) -> None:
        prices = self.world.fill_slot_data()["shop_prices"]
        self.assertTrue(prices)
        self.assertTrue(all(0 <= p <= 20 * 1.3 ** 12 for p in prices.values()))


class TestNoMachineProgression(BioShockTestBase):
    options = {"location_scope": "plus_safes", "progression_in_machines": False}


class TestKeys(BioShockTestBase):
    options = {"level_keys": True, "starting_kit": "none", "location_scope": "key"}


class TestEverything(BioShockTestBase):
    options = {"location_scope": "everything", "little_sisters": True, "enemy_corpses": 3, "trap_percentage": 25}
