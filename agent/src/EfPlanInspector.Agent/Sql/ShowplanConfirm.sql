-- With SHOWPLAN_XML on this returns a plan document instead of the value 1. Anything else means showplan is
-- not on, and the caller must not run the statement that follows.
SELECT 1 AS showplan_probe;
