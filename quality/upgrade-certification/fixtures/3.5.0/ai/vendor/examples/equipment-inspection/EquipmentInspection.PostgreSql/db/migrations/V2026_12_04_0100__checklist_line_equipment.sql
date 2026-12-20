ALTER TABLE doc_example_checklist_checks
    ADD COLUMN equipment_id uuid REFERENCES cat_example_equipment(catalog_id);
